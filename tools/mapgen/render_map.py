"""Hardware-GPU ModernGL orthographic top-down renderer (Windows WGL GPU + Linux EGL fallback).
Supports full surface maps AND automatic interior floor / underground slicing (--layers auto):
- Outdoor terrain maps: terrain-relative Y slicing (underground, floor_1, floor_2, floor_3) so roofs
  are removed across uneven hillsides without cutting off hills.
- Indoor / multi-story maps (Factory, Labs, End of the Line): auto-detected absolute-Y floor slabs.
Outputs cropped transparent RGBA layer PNGs + <prefix>_layers.json (Y ranges, pixel_rect, XZ footprints)
+ 2K overview + layers contact-sheet preview.
"""
import os, sys, json, time, math, argparse, collections, platform
from concurrent.futures import ThreadPoolExecutor, wait, FIRST_COMPLETED
import numpy as np
from PIL import Image, ImageDraw
from scipy.ndimage import gaussian_filter, label as nd_label, maximum_filter
import moderngl


PROGRESS_PREFIX = '@@PROGRESS'
RENDER_VERSION = 2


def emit_progress(phase, done, total, detail=''):
    """Machine-readable progress line for the in-app generator (ignored by humans reading the log)."""
    detail = str(detail).replace('|', '/').replace(chr(10), ' ')
    print(f"{PROGRESS_PREFIX}|{phase}|{int(done)}|{int(total)}|{detail}", flush=True)

SHADOW_VS = """
#version 330
in vec3 in_pos;
in mat4 in_model;
uniform mat4 u_light_vp;
out vec3 v_world_pos;
void main() {
    vec4 wp = in_model * vec4(in_pos, 1.0);
    v_world_pos = wp.xyz;
    gl_Position = u_light_vp * wp;
}
"""
SHADOW_FS = """
#version 330
in vec3 v_world_pos;
uniform sampler2D u_terr_h;
uniform int u_clip_mode;
uniform float u_clip_y_min; uniform float u_clip_y_max;
uniform vec4 u_terr_bounds;
void main() {
    float ref_y = v_world_pos.y;
    if (u_clip_mode == 1) {
        vec2 tuv = vec2(
            clamp((v_world_pos.x - u_terr_bounds.x) / max(u_terr_bounds.y - u_terr_bounds.x, 1.0), 0.0, 1.0),
            clamp((v_world_pos.z - u_terr_bounds.z) / max(u_terr_bounds.w - u_terr_bounds.z, 1.0), 0.0, 1.0)
        );
        ref_y = v_world_pos.y - texture(u_terr_h, tuv).r;
    }
    if (ref_y > u_clip_y_max || ref_y < u_clip_y_min) discard;
}
"""

MESH_VS = """
#version 330
in vec3 in_pos; in vec3 in_nrm; in vec2 in_uv; in mat4 in_model;
uniform mat4 u_vp; uniform mat4 u_light_vp; uniform vec2 u_uv_scale; uniform vec2 u_uv_off;
uniform float u_depth_bias;
out vec3 v_world_pos; out vec3 v_world_nrm; out vec2 v_uv; out vec4 v_light_pos;
void main() {
    vec4 wp = in_model * vec4(in_pos, 1.0);
    v_world_pos = wp.xyz;
    v_world_nrm = normalize(transpose(inverse(mat3(in_model))) * in_nrm);
    v_uv = in_uv * u_uv_scale + u_uv_off;
    v_light_pos = u_light_vp * wp;
    gl_Position = u_vp * wp;
    gl_Position.z -= u_depth_bias * gl_Position.w;
}
"""

MESH_FS = """
#version 330
in vec3 v_world_pos; in vec3 v_world_nrm; in vec2 v_uv; in vec4 v_light_pos;
uniform sampler2D u_tex; uniform sampler2D u_shadow; uniform sampler2D u_terr_h;
uniform int u_has_tex; uniform int u_flip_v; uniform vec4 u_color; uniform float u_cutoff;
uniform int u_is_water; uniform int u_is_foliage; uniform vec3 u_sun_dir;
uniform int u_use_alpha; uniform int u_shadows_on;
uniform int u_clip_mode; // 0 = abs world Y, 1 = terrain-relative Y
uniform int u_interior_mode; // 0 = outdoor sunlit, 1 = interior/underground cut (no roof shadow, brighter fill)
uniform float u_clip_y_min; uniform float u_clip_y_max;
uniform vec4 u_terr_bounds; // (min_x, max_x, min_z, max_z)
out vec4 f_color;

float calc_shadow(vec4 lp, float ndl) {
    vec3 proj = lp.xyz / lp.w * 0.5 + 0.5;
    if (proj.x < 0.0 || proj.x > 1.0 || proj.y < 0.0 || proj.y > 1.0 || proj.z > 1.0) return 1.0;
    float bias = max(0.0010 * (1.0 - ndl), 0.00035);
    float s = 0.0;
    vec2 texel = 1.0 / vec2(textureSize(u_shadow, 0));
    for (int x = -2; x <= 2; ++x)
        for (int y = -2; y <= 2; ++y)
            s += (proj.z - bias > texture(u_shadow, proj.xy + vec2(x, y) * texel).r) ? 0.0 : 1.0;
    return s / 25.0;
}

void main() {
    float ref_y = v_world_pos.y;
    if (u_clip_mode == 1) {
        vec2 tuv = vec2(
            clamp((v_world_pos.x - u_terr_bounds.x) / max(u_terr_bounds.y - u_terr_bounds.x, 1.0), 0.0, 1.0),
            clamp((v_world_pos.z - u_terr_bounds.z) / max(u_terr_bounds.w - u_terr_bounds.z, 1.0), 0.0, 1.0)
        );
        float th = texture(u_terr_h, tuv).r;
        ref_y = v_world_pos.y - th;
    }
    if (ref_y > u_clip_y_max || ref_y < u_clip_y_min) discard;

    vec4 alb = u_color;
    if (u_has_tex == 1) alb *= texture(u_tex, (u_flip_v == 1) ? vec2(v_uv.x, 1.0 - v_uv.y) : v_uv);
    if (u_cutoff > 0.01) {
        float a = (u_is_foliage == 1) ? pow(clamp(alb.a, 0.0, 1.0), 0.55) : alb.a;
        if (a < u_cutoff) discard;
    }
    if (u_use_alpha == 1 && alb.a < 0.06) discard;
    if (u_is_water == 1) {
        float w1 = sin(v_world_pos.x * 0.55 + v_world_pos.z * 0.35) * 0.018;
        float w2 = cos(v_world_pos.x * 0.24 - v_world_pos.z * 0.62) * 0.012;
        float rip = w1 + w2;
        vec3 base_w = vec3(0.20, 0.32, 0.36);
        f_color = vec4(clamp(base_w + vec3(rip*0.7, rip*0.95, rip), 0.0, 1.0), 1.0);
        return;
    }
    vec3 N = normalize(v_world_nrm);
    if (N.y < 0.0) N = -N;
    float ndl = max(dot(N, u_sun_dir), 0.0);
    vec3 lin = pow(clamp(alb.rgb, 0.0, 1.0), vec3(2.2));
    if (u_interior_mode == 1) {
        // Angled interior key light + hemisphere ambient + floor-clipped directional shadows
        // (shadow casters above the floor's clip range are removed, so ceilings do not black out the floor).
        float shi = (u_shadows_on == 1) ? calc_shadow(v_light_pos, ndl) : 1.0;
        float wall_contrast = mix(0.58, 1.08, clamp(N.y, 0.0, 1.0));
        vec3 amb_i = mix(vec3(0.24, 0.24, 0.25), vec3(0.44, 0.44, 0.45), clamp(N.y * 0.5 + 0.5, 0.0, 1.0));
        vec3 lit = lin * (amb_i + vec3(0.78, 0.75, 0.70) * ndl * mix(0.06, 1.0, shi)) * wall_contrast;
        lit = lit / (lit + vec3(0.82)) * 1.55;
        float ai = (u_use_alpha == 1) ? clamp(alb.a, 0.0, 1.0) : 1.0;
        f_color = vec4(pow(clamp(lit, 0.0, 1.0), vec3(1.0 / 2.2)), ai);
        return;
    }
    float sh = calc_shadow(v_light_pos, ndl);
    vec3 amb = mix(vec3(0.16, 0.15, 0.13), vec3(0.32, 0.36, 0.42), clamp(N.y * 0.5 + 0.5, 0.0, 1.0));
    vec3 lit = lin * (amb + vec3(1.16, 1.09, 0.97) * ndl * 1.06 * mix(0.42, 1.0, sh));
    if (u_is_foliage == 1) lit *= vec3(0.95, 0.96, 0.92);
    lit = lit / (lit + vec3(0.85)) * 1.66;
    float ao_ = (u_use_alpha == 1) ? clamp(alb.a, 0.0, 1.0) : 1.0;
    f_color = vec4(pow(clamp(lit, 0.0, 1.0), vec3(1.0 / 2.2)), ao_);
}
"""

def create_gl_context():
    if platform.system() == 'Windows':
        ctx = moderngl.create_standalone_context()
    else:
        ctx = moderngl.create_standalone_context(backend='egl')
    print(f"OpenGL Context: {ctx.info.get('GL_RENDERER')} (GL {ctx.version_code})", flush=True)
    return ctx

def build_ortho_vp(min_x, max_x, min_z, max_z, y_min, y_max):
    M = np.zeros((4, 4), dtype=np.float32)
    dx, dz, dy = max_x - min_x, max_z - min_z, y_max - y_min
    M[0,0] = -2.0/dx; M[0,3] = (max_x+min_x)/dx
    M[1,2] = -2.0/dz; M[1,3] = (max_z+min_z)/dz
    M[2,1] = -2.0/dy; M[2,3] = (y_max+y_min)/dy
    M[3,3] = 1.0
    return M

def build_sun_vp(min_x, max_x, min_z, max_z, sun_dir):
    cx, cz = 0.5*(min_x+max_x), 0.5*(min_z+max_z)
    eye = np.array([cx, 0.0, cz], dtype=np.float32) + sun_dir * 900.0
    target = np.array([cx, 0.0, cz], dtype=np.float32)
    f = target - eye; f /= np.linalg.norm(f)
    r = np.cross(f, np.array([0,0,-1], dtype=np.float32)); r /= np.linalg.norm(r)
    u = np.cross(r, f)
    V = np.eye(4, dtype=np.float32)
    V[0,:3]=r; V[0,3]=-np.dot(r,eye); V[1,:3]=u; V[1,3]=-np.dot(u,eye); V[2,:3]=-f; V[2,3]=np.dot(f,eye)
    R = max(max_x-min_x, max_z-min_z) * 0.75
    P = np.zeros((4,4), dtype=np.float32)
    P[0,0]=1/R; P[1,1]=1/R; P[2,2]=-2/1800.0; P[2,3]=-2000/1800.0; P[3,3]=1.0
    return P @ V

def build_terrain_mesh(heights, pos, size, step=2):
    hs = heights[::step, ::step]; gh, gw = hs.shape; sx, _, sz = size
    gx, gz = np.meshgrid(np.linspace(pos[0], pos[0]+sx, gw, dtype=np.float32), np.linspace(pos[2], pos[2]+sz, gh, dtype=np.float32))
    dh_dz, dh_dx = np.gradient(hs, sz/(gh-1), sx/(gw-1))
    nx, ny, nz = -dh_dx, np.ones_like(hs), -dh_dz
    nl = np.sqrt(nx*nx+ny*ny+nz*nz) + 1e-8; nx/=nl; ny/=nl; nz/=nl
    gu, gv = np.meshgrid(np.linspace(0,1,gw,dtype=np.float32), np.linspace(0,1,gh,dtype=np.float32))
    verts = np.stack([gx, hs, gz, nx, ny, nz, gu, gv], axis=-1).reshape(-1, 8).astype(np.float32)
    rr, cc = np.meshgrid(np.arange(gh-1, dtype=np.uint32), np.arange(gw-1, dtype=np.uint32), indexing='ij')
    i0 = (rr*gw+cc).ravel(); i1=i0+1; i2=i0+gw; i3=i2+1
    idx = np.empty(len(i0)*6, dtype=np.uint32)
    idx[0::6]=i0; idx[1::6]=i2; idx[2::6]=i1; idx[3::6]=i1; idx[4::6]=i2; idx[5::6]=i3
    return verts, idx

def bake_terrain_height_grid(scene, cache_dir, min_x, max_x, min_z, max_z, grid_res=512):
    grid = np.full((grid_res, grid_res), -9999.0, dtype=np.float32)
    xs = np.linspace(min_x, max_x, grid_res, dtype=np.float32)
    zs = np.linspace(min_z, max_z, grid_res, dtype=np.float32)
    for td in scene['terrains']:
        h = np.load(os.path.join(cache_dir, td['height_npy']))
        px, py, pz = td['pos']; sx, _, sz = td['size']
        gh, gw = h.shape
        ix = np.where((xs >= px) & (xs <= px + sx))[0]
        iz = np.where((zs >= pz) & (zs <= pz + sz))[0]
        if len(ix) == 0 or len(iz) == 0: continue
        u = np.clip(((xs[ix] - px) / sx) * (gw - 1), 0, gw - 1).astype(np.int32)
        v = np.clip(((zs[iz] - pz) / sz) * (gh - 1), 0, gh - 1).astype(np.int32)
        grid[np.ix_(iz, ix)] = h[np.ix_(v, u)]
    valid = grid > -9000.0
    if valid.any():
        med = float(np.median(grid[valid]))
        grid[~valid] = med
    else:
        grid[:] = 0.0
    return grid

INDOOR_MAP_MAX_FLOOR_Y = {
    'factory': 9.5,
    'labs': 6.5,
    'the-labyrinth': 6.5,
}

def canonical_indoor_map(name):
    key = ''.join(ch for ch in str(name or '').strip().lower() if ch.isalnum())
    if key in ('factory', 'factoryday', 'factory4day', 'factory4night', 'nightfactory'):
        return 'factory'
    if key in ('labs', 'lab', 'thelab', 'laboratory'):
        return 'labs'
    if key in ('thelabyrinth', 'labyrinth'):
        return 'the-labyrinth'
    return None

def indoor_max_floor_y(map_name):
    cm = canonical_indoor_map(map_name)
    return INDOOR_MAP_MAX_FLOOR_Y.get(cm) if cm else None

def is_oob_backdrop_mesh(mesh_name, map_name):
    """True for known out-of-bounds backdrop props baked far outside a playable indoor building."""
    ml = str(mesh_name or '').lower()
    cm = canonical_indoor_map(map_name)
    if cm == 'factory' and 'collector_tunnel' in ml:
        return True
    return False

def pick_indoor_ground_floor(floors):
    """Choose the main ground-floor Y-slice from detected indoor floors (preferring typical spawn height ~0.5 m)."""
    if not floors:
        return (-1.0, 2.5)
    for lo, hi in floors:
        if lo <= 0.5 <= hi:
            return (lo, hi)
    for lo, hi in floors:
        if lo <= 0.0 <= hi:
            return (lo, hi)
    return min(floors, key=lambda f: abs(0.5 * (f[0] + f[1]) - 0.5))

def make_contiguous_floor_ranges(floors):
    """
    Build contiguous (player_y_min, player_y_max) ranges for ordered indoor floor clip slices [(ylo, yhi), ...]
    so automatic floor selection never hits a vertical gap between floors and falls back to the roof.
    """
    n = len(floors)
    if n == 0:
        return []
    ranges = []
    for i, (ylo, yhi) in enumerate(floors):
        if i == 0:
            pymin = round(ylo - 2.0, 2)
        else:
            prev_hi = floors[i - 1][1]
            pymin = round(0.5 * (prev_hi + ylo), 2) if prev_hi < ylo else round(ylo - 0.3, 2)
        if i == n - 1:
            pymax = round(yhi + 4.0, 2)
        else:
            next_lo = floors[i + 1][0]
            pymax = round(0.5 * (yhi + next_lo), 2) if yhi < next_lo else round(yhi + 0.2, 2)
        ranges.append((pymin, pymax))
    return ranges

def detect_indoor_floors(xforms, mesh_ids, meshes_meta, map_name=None):
    """Auto-detect dominant horizontal floor Y-elevations for multi-story indoor maps (Factory, Labs, Labyrinth)."""
    max_y = indoor_max_floor_y(map_name)
    ys, ws = [], []
    for i in range(len(mesh_ids)):
        mm = meshes_meta[int(mesh_ids[i])]
        if is_oob_backdrop_mesh(mm.get('name', ''), map_name):
            continue
        W = xforms[i]
        ext = np.abs(W[:3, :3]) @ (np.array(mm['bmax']) - np.array(mm['bmin']))
        area = float(ext[0] * ext[2])
        if area < 4.0 or area > 20000.0 or ext[1] > 4.5:
            continue
        c = W[:3, :3] @ (0.5 * (np.array(mm['bmin']) + np.array(mm['bmax']))) + W[:3, 3]
        y_bot = float(c[1] - 0.5 * ext[1])
        if max_y is not None and y_bot >= max_y:
            continue
        ys.append(y_bot)
        ws.append(min(area, 400.0))
    if not ys:
        return [(-5.0, 3.0)]
    ys = np.array(ys, dtype=np.float32); ws = np.array(ws, dtype=np.float32)
    lo, hi = float(np.percentile(ys, 2)) - 1.0, float(np.percentile(ys, 98)) + 1.0
    bins = np.arange(math.floor(lo), math.ceil(hi) + 1.0, 0.5)
    if len(bins) < 4:
        return [(lo, hi + 3.0)]
    hist, edges = np.histogram(ys, bins=bins, weights=ws)
    smooth = gaussian_filter(hist.astype(np.float32), sigma=1.2)
    # Greedily pick peaks at least 3.0m apart
    order = np.argsort(smooth)[::-1]
    peaks = []
    max_v = float(smooth[order[0]]) if len(order) else 0.0
    for idx in order:
        if smooth[idx] < max_v * 0.08:
            break
        py = float(0.5 * (edges[idx] + edges[idx + 1]))
        if all(abs(py - p) >= 3.0 for p in peaks):
            peaks.append(py)
        if len(peaks) >= 6:
            break
    peaks.sort()
    specs = []
    for i, py in enumerate(peaks):
        y_lo = py - 0.45
        y_hi = min(py + 2.75, peaks[i+1] - 0.35) if i + 1 < len(peaks) else py + 2.85
        if y_hi - y_lo < 1.2:
            y_hi = y_lo + 2.2
        specs.append((round(y_lo, 2), round(y_hi, 2)))
    return specs

def extract_footprints(alpha_mask, min_x, max_x, min_z, max_z, max_boxes=48):
    """Extract world-space XZ AABBs of connected non-transparent interior regions."""
    h, w = alpha_mask.shape
    ds = max(1, h // 256)
    small = alpha_mask[::ds, ::ds] > 16
    lbl, n = nd_label(small)
    if n == 0:
        return []
    sh, sw = small.shape
    boxes = []
    for cid in range(1, n + 1):
        ys, xs = np.where(lbl == cid)
        if len(xs) < 3:
            continue
        px0, px1 = int(xs.min()) / sw, (int(xs.max()) + 1) / sw
        py0, py1 = int(ys.min()) / sh, (int(ys.max()) + 1) / sh
        # Remember px = (max_x - world_x)/(max_x - min_x), py = (world_z - min_z)/(max_z - min_z)
        wx_max = round(max_x - px0 * (max_x - min_x), 1)
        wx_min = round(max_x - px1 * (max_x - min_x), 1)
        wz_min = round(min_z + py0 * (max_z - min_z), 1)
        wz_max = round(min_z + py1 * (max_z - min_z), 1)
        area = (wx_max - wx_min) * (wz_max - wz_min)
        boxes.append((area, [wx_min, wz_min, wx_max, wz_max]))
    boxes.sort(key=lambda t: t[0], reverse=True)
    return [b for _, b in boxes[:max_boxes]]

# ---- Tiled detail pyramid (--tiles) --------------------------------------------------------------
# Writes a small overview plus 512 px detail tiles so the overlay can stream only what is on screen.

def pyramid_level_sizes(span_m, detail_ppm, overview_px, levels=None, max_px=131072):
    """Level pixel sizes, coarsest first. The finest level is about detail_ppm pixels per metre; each coarser
    level halves it while it is still larger than the overview. `levels` caps how many tiled levels exist."""
    finest = int(math.ceil(span_m * float(detail_ppm)))
    finest = max(overview_px + 1, min(finest, max_px))
    sizes = [finest]
    while True:
        nxt = int(math.ceil(sizes[-1] / 2.0))
        if nxt <= overview_px * 1.25:
            break
        sizes.append(nxt)
    sizes.reverse()
    if levels is not None and levels > 0:
        sizes = sizes[-int(levels):]
    return sizes


# ---- Per-layer detail: lighter outdoor surface, full-detail interiors (--surface-ppm) ----------------
# Every layer shares the same level sizes (a quadtree over the whole map). --detail-ppm sets the finest level for
# the interior/underground floor layers; --surface-ppm can stop the outdoor surface layer at a coarser level.

AUTO_SURFACE_PPM = 25.0
SMALL_MAP_SPAN_M = 500.0
SMALL_MAP_NAMES = {'factory', 'labs', 'lab', 'groundzero', 'icebreaker', 'labyrinth', 'thelabyrinth'}


def parse_surface_ppm(text):
    """--surface-ppm value: None (not given), 'auto', or a positive number of pixels per metre."""
    if text is None:
        return None
    s = str(text).strip().lower()
    if s in ('', 'none', 'same'):
        return None
    if s == 'auto':
        return 'auto'
    try:
        v = float(s)
    except ValueError:
        raise argparse.ArgumentTypeError('--surface-ppm must be a positive number or "auto"')
    if not math.isfinite(v) or v <= 0:
        raise argparse.ArgumentTypeError('--surface-ppm must be a positive number or "auto"')
    return v


def is_small_map(map_name, span_m):
    """Small / mostly indoor maps (Factory, Labs, Ground Zero) or any map whose square span is at most 500 m."""
    n = ''.join(ch for ch in str(map_name or '').lower() if ch.isalnum())
    if n in ('factoryday', 'factory4day', 'factory4night', 'nightfactory'):
        n = 'factory'
    if n in ('thelab', 'laboratory'):
        n = 'labs'
    if n in ('groundzero21', 'groundzerotutorial'):
        n = 'groundzero'
    if n in ('thelabyrinth',):
        n = 'labyrinth'
    return n in SMALL_MAP_NAMES or float(span_m) <= SMALL_MAP_SPAN_M


def resolve_surface_ppm(surface_ppm, detail_ppm, span_m, map_name):
    """Effective surface pixels per metre. Never above detail_ppm. 'auto': small maps keep detail_ppm, bigger maps
    use min(detail_ppm, 25)."""
    detail = float(detail_ppm)
    if surface_ppm is None:
        return detail
    if surface_ppm == 'auto':
        return detail if is_small_map(map_name, span_m) else min(detail, AUTO_SURFACE_PPM)
    return min(float(surface_ppm), detail)


def surface_level_count(sizes, span_m, surface_ppm):
    """How many levels (from the coarsest) the surface keeps so its finest level is about surface_ppm px/m: the
    finest level whose density is <= surface_ppm (10% tolerance for rounding), at least the coarsest level."""
    if not sizes:
        return 0
    limit = float(surface_ppm) * 1.10
    keep = 0
    for L in sizes:
        if L / float(span_m) <= limit:
            keep += 1
        else:
            break
    return max(1, keep)


def remove_deeper_level_dirs(out_dir, layer_id, keep_levels):
    """Deletes tiles/<layer>/z<N> folders with N >= keep_levels (stale deeper zooms from an earlier, sharper render)."""
    root = os.path.join(out_dir, 'tiles', layer_id)
    removed = []
    if not os.path.isdir(root):
        return removed
    for name in sorted(os.listdir(root)):
        if name.startswith('z') and name[1:].isdigit() and int(name[1:]) >= keep_levels:
            import shutil
            shutil.rmtree(os.path.join(root, name), ignore_errors=True)
            removed.append(name)
    return removed


def tile_grid(level_px, tile_size):
    return (level_px + tile_size - 1) // tile_size


def tile_pixel_rect(col, row, level_px, tile_size):
    x0, y0 = col * tile_size, row * tile_size
    return x0, y0, min(tile_size, level_px - x0), min(tile_size, level_px - y0)


def tile_world_rect(col, row, level_px, tile_size, bounds):
    """World rectangle (min_x, max_x, min_z, max_z) covered by a tile. West (+X) is left, north (-Z) is top."""
    min_x, max_x, min_z, max_z = bounds
    x0, y0, w, h = tile_pixel_rect(col, row, level_px, tile_size)
    sx, sz = (max_x - min_x) / level_px, (max_z - min_z) / level_px
    return (max_x - (x0 + w) * sx, max_x - x0 * sx, min_z + y0 * sz, min_z + (y0 + h) * sz)


def parse_region(text):
    """'min_x,min_z,max_x,max_z' (world metres) -> tuple."""
    if text is None:
        return None
    parts = [float(v) for v in str(text).replace(';', ',').split(',') if v.strip()]
    if len(parts) != 4:
        raise ValueError('region must be min_x,min_z,max_x,max_z')
    x0, z0, x1, z1 = parts
    return (min(x0, x1), min(z0, z1), max(x0, x1), max(z0, z1))


def region_tile_range(region, level_px, tile_size, bounds):
    """Inclusive tile column/row range touching a world region; None when the region misses the map."""
    cols = rows = tile_grid(level_px, tile_size)
    if region is None:
        return 0, cols - 1, 0, rows - 1
    min_x, max_x, min_z, max_z = bounds
    rx0, rz0, rx1, rz1 = region
    if rx1 < min_x or rx0 > max_x or rz1 < min_z or rz0 > max_z:
        return None
    # px = (max_x - x) / span * level ; py = (z - min_z) / span * level
    px_left = (max_x - min(rx1, max_x)) / (max_x - min_x) * level_px
    px_right = (max_x - max(rx0, min_x)) / (max_x - min_x) * level_px
    py_top = (max(rz0, min_z) - min_z) / (max_z - min_z) * level_px
    py_bot = (min(rz1, max_z) - min_z) / (max_z - min_z) * level_px
    c0 = max(0, int(math.floor(px_left / tile_size)))
    c1 = min(cols - 1, int(math.floor(max(px_right - 1e-9, px_left) / tile_size)))
    r0 = max(0, int(math.floor(py_top / tile_size)))
    r1 = min(rows - 1, int(math.floor(max(py_bot - 1e-9, py_top) / tile_size)))
    if c1 < c0 or r1 < r0:
        return None
    return c0, c1, r0, r1


def tile_is_empty(rgba, transparent, bg=(17, 19, 23), tol=3):
    """Floor tiles: fully transparent. Surface tiles: entirely the empty background colour."""
    if transparent:
        return not bool((rgba[:, :, 3] > 0).any())
    diff = np.abs(rgba[:, :, :3].astype(np.int16) - np.array(bg, dtype=np.int16))
    return not bool((diff > tol).any())


def tile_ext(transparent):
    """Default layer extension: opaque surfaces use JPEG; transparent floors default to PNG."""
    return 'png' if transparent else 'jpg'


def tile_is_opaque(rgba):
    """True when every pixel in an RGBA tile has full alpha (255)."""
    return bool(rgba.ndim == 3 and rgba.shape[2] == 4 and int(rgba[:, :, 3].min()) == 255)


def tile_save_ext(rgba, transparent):
    """Opaque tiles (surface, or fully opaque interior floor tiles) save as JPEG; alpha-edge tiles stay PNG."""
    if not transparent or tile_is_opaque(rgba):
        return 'jpg'
    return 'png'


def build_occupancy_mask(alpha, margin_px=3):
    """Conservative boolean occupancy mask from a low-res floor alpha array, dilated by margin_px."""
    mask = np.asarray(alpha) > 0
    if margin_px > 0 and mask.any():
        mask = maximum_filter(mask, size=2 * int(margin_px) + 1)
    return mask


def tile_mask_occupied(mask, col, row, level_px, tile_size):
    """True if any pixel in the dilated occupancy mask overlaps tile (col, row) at level_px."""
    if mask is None:
        return True
    mh, mw = mask.shape[:2]
    x0, y0, w, h = tile_pixel_rect(col, row, level_px, tile_size)
    mx0 = max(0, int(math.floor(x0 * mw / float(level_px))))
    my0 = max(0, int(math.floor(y0 * mh / float(level_px))))
    mx1 = min(mw, max(mx0 + 1, int(math.ceil((x0 + w) * mw / float(level_px)))))
    my1 = min(mh, max(my0 + 1, int(math.ceil((y0 + h) * mh / float(level_px)))))
    return bool(mask[my0:my1, mx0:mx1].any())


def load_occupancy_mask_from_overview(overview_path, pixel_rect, reg_size, mask_res=2048, margin_px=3):
    """Rebuilds a conservative full-map occupancy mask from a cropped floor overview PNG."""
    if not overview_path or not os.path.exists(overview_path) or not pixel_rect or reg_size <= 0:
        return None
    try:
        with Image.open(overview_path) as im:
            a = np.asarray(im.convert('RGBA'))[:, :, 3]
        rx, ry, rw, rh = [float(v) for v in pixel_rect]
        if rw <= 0 or rh <= 0:
            return None
        scale = float(mask_res) / float(reg_size)
        x0 = max(0, int(math.floor(rx * scale)))
        y0 = max(0, int(math.floor(ry * scale)))
        w = max(1, min(mask_res - x0, int(math.ceil(rw * scale))))
        h = max(1, min(mask_res - y0, int(math.ceil(rh * scale))))
        resized = np.asarray(Image.fromarray(a, 'L').resize((w, h), Image.Resampling.BILINEAR))
        full = np.zeros((mask_res, mask_res), dtype=np.uint8)
        full[y0:y0 + h, x0:x0 + w] = resized
        return build_occupancy_mask(full, margin_px=margin_px)
    except Exception:
        return None


def tile_rel_path(layer_id, level, col, row, ext='png'):
    return f"tiles/{layer_id}/z{level}/{col}_{row}.{ext}"


def remove_file(path):
    try:
        os.remove(path)
    except FileNotFoundError:
        pass


def alternate_image_path(path):
    base, ext = os.path.splitext(path)
    return base + ('.png' if ext.lower() == '.jpg' else '.jpg')


def save_opaque_jpeg(im, path):
    (im if im.mode == 'RGB' else im.convert('RGB')).save(path, format='JPEG', quality=92, subsampling=0)


def save_image_file(im, path, compress_level=None):
    if path.lower().endswith('.jpg'):
        save_opaque_jpeg(im, path)
    elif compress_level is not None:
        im.save(path, compress_level=compress_level)
    else:
        im.save(path, optimize=True)


def save_tile_image(arr, path, transparent):
    im = Image.fromarray(arr, 'RGBA')
    if not transparent or path.lower().endswith('.jpg'):
        save_opaque_jpeg(im, path)
    else:
        im.save(path, compress_level=4)
    remove_file(alternate_image_path(path))


def remove_tile_files(path):
    remove_file(path)
    remove_file(alternate_image_path(path))


def slice_image_to_tiles(img, out_dir, layer_id, level, tile_size, transparent, region=None, bounds=None, level_px=None):
    """Cuts an already rendered level image (level_px square, RGBA or RGB) into tiles. Used by tests and for
    re-tiling existing renders. Returns the sorted list of written 'col_row' ids."""
    arr = np.asarray(img.convert('RGBA'))
    L = arr.shape[0] if level_px is None else level_px
    n = tile_grid(L, tile_size)
    rng = region_tile_range(region, L, tile_size, bounds) if region is not None else (0, n - 1, 0, n - 1)
    written = []
    if rng is None:
        return written
    c0, c1, r0, r1 = rng
    for row in range(r0, r1 + 1):
        for col in range(c0, c1 + 1):
            x0, y0, w, h = tile_pixel_rect(col, row, L, tile_size)
            t = arr[y0:y0 + h, x0:x0 + w]
            rel = tile_rel_path(layer_id, level, col, row, tile_ext(transparent))
            p = os.path.join(out_dir, rel)
            if tile_is_empty(t, transparent):
                remove_tile_files(p)
                continue
            os.makedirs(os.path.dirname(p), exist_ok=True)
            im = Image.fromarray(t, 'RGBA')
            if transparent:
                im.save(p, optimize=True)
                remove_file(alternate_image_path(p))
            else:
                save_tile_image(t, p, False)
            written.append(f"{col}_{row}")
    return written


def build_tiles_manifest(map_name, tile_size, overview_file, overview_px, reg, bounds, detail_ppm, layers, partial_region=None):
    min_x, max_x, min_z, max_z = bounds
    doc = {
        'format': 'tarkov-overlay-tiles',
        'version': 1,
        'render_version': RENDER_VERSION,
        'map': map_name,
        'tile_size': int(tile_size),
        'overview': {'file': overview_file, 'width': int(overview_px), 'height': int(overview_px)},
        'registration': {'file': reg, 'width': None, 'height': None},
        'world_bounds': {'min_x': min_x, 'max_x': max_x, 'min_z': min_z, 'max_z': max_z},
        'detail_pixels_per_meter': float(detail_ppm),
        'orientation': {'north': '-Z (top, py=0)', 'west': '+X (left, px=0)'},
        'tile_path': 'tiles/<layer>/z<level>/<col>_<row>.<ext>',
        'layers': layers,
    }
    if partial_region is not None:
        doc['partial_region'] = {'min_x': partial_region[0], 'min_z': partial_region[1], 'max_x': partial_region[2], 'max_z': partial_region[3]}
    return doc


# ---- Playable-border tile culling (--tiles) -------------------------------------------------------
# Border outlines (closed polygons in world X/Z, from TarkovLootDesk, used with permission) live in borders/<map>.json
# next to this script. Most maps store the border as many thin strip polygons; the playable area is recovered by
# rasterising them as walls, sealing small gaps, and flood-filling the outside. Detail tiles whose world rectangle
# lies completely outside the playable area plus a margin are not rendered.

BORDER_FILES = {
    'woods': 'woods', 'factory': 'factory', 'labs': 'labs', 'lab': 'labs', 'groundzero': 'groundzero',
    'customs': 'customs', 'interchange': 'interchange', 'reserve': 'reserve', 'shoreline': 'shoreline',
    'lighthouse': 'lighthouse', 'streets': 'streets',
}


def canonical_border_map(name):
    n = ''.join(ch for ch in str(name or '').lower() if ch.isalnum())
    if n in ('factoryday', 'factory4day', 'factory4night', 'nightfactory'):
        n = 'factory'
    if n in ('thelab', 'laboratory'):
        n = 'labs'
    if n in ('streetsoftarkov',):
        n = 'streets'
    if n in ('sandbox', 'sandboxhigh', 'groundzero21', 'groundzerotutorial'):
        n = 'groundzero'
    return BORDER_FILES.get(n)


def find_border_file(map_name, explicit=None):
    if explicit:
        return explicit if os.path.exists(explicit) else None
    key = canonical_border_map(map_name)
    if key is None:
        return None
    p = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'borders', key + '.json')
    return p if os.path.exists(p) else None


def load_border_shapes(path):
    """Reads [[{"X":..,"Z":..}, ...], ...] (or [[x, z], ...]) into a list of polygons."""
    data = json.load(open(path, encoding='utf-8-sig'))
    if isinstance(data, dict):
        data = data.get('shapes') or data.get('borders') or []
    shapes = []
    for shape in data:
        pts = []
        for p in shape:
            if isinstance(p, dict):
                pts.append((float(p['X']), float(p['Z'])))
            else:
                pts.append((float(p[0]), float(p[1])))
        if len(pts) >= 3 and all(math.isfinite(v) for pt in pts for v in pt):
            shapes.append(pts)
    return shapes


class BorderTileCull:
    """Raster mask of the playable area (+ margin) used to skip out-of-bounds detail tiles."""

    def __init__(self, shapes, margin_m=30.0, ppm=1.0, max_gap_m=20.0):
        from scipy import ndimage
        self.ppm = float(ppm)
        self.margin_m = float(margin_m)
        pts = [p for s in shapes for p in s]
        if not pts:
            raise ValueError('no border shapes')
        pad = self.margin_m + max_gap_m + 20.0
        self.max_x = max(p[0] for p in pts) + pad      # image left edge (west = +X)
        self.min_z = min(p[1] for p in pts) - pad      # image top edge (north = -Z)
        min_x = min(p[0] for p in pts) - pad
        max_z = max(p[1] for p in pts) + pad
        W = int(math.ceil((self.max_x - min_x) * self.ppm)) + 1
        H = int(math.ceil((max_z - self.min_z) * self.ppm)) + 1
        im = Image.new('L', (W, H), 0)
        dr = ImageDraw.Draw(im)
        for s in shapes:
            dr.polygon([self.to_px(x, z) for x, z in s], fill=255, outline=255)
        wall0 = np.array(im) > 0
        self.gap_closed_m = None
        playable = None
        for gap in range(0, int(max_gap_m) + 1):
            it = int(round(gap * self.ppm))
            wall = ndimage.binary_dilation(wall0, iterations=it) if it > 0 else wall0
            lab, _ = ndimage.label(~wall)
            edge = np.unique(np.concatenate([lab[0, :], lab[-1, :], lab[:, 0], lab[:, -1]]))
            outside = np.isin(lab, edge[edge != 0])
            inside = (~wall) & (~outside)
            # A real interior covers a good share of the border extent; small sealed pockets do not count.
            if inside.sum() >= 0.05 * inside.size:
                playable = inside | wall0
                self.gap_closed_m = gap
                break
        if playable is None and wall0.mean() >= 0.25:
            # A single filled footprint polygon (The Lab): the filled shape itself is the playable area.
            playable = wall0
        if playable is None:
            raise ValueError('border outlines do not enclose a playable area')
        it = int(math.ceil(self.margin_m * self.ppm))
        self.keep = ndimage.binary_dilation(playable, iterations=it) if it > 0 else playable
        self.playable_fraction = float(playable.mean())

    def to_px(self, x, z):
        return (self.max_x - x) * self.ppm, (z - self.min_z) * self.ppm

    def tile_outside(self, rect):
        """True when the world rect (min_x, max_x, min_z, max_z) does not touch the playable area + margin."""
        min_x, max_x, min_z, max_z = rect
        H, W = self.keep.shape
        left, top = self.to_px(max_x, min_z)
        right, bot = self.to_px(min_x, max_z)
        c0 = max(0, int(math.floor(left)))
        c1 = min(W, int(math.ceil(right)) + 1)
        r0 = max(0, int(math.floor(top)))
        r1 = min(H, int(math.ceil(bot)) + 1)
        if c0 >= c1 or r0 >= r1:
            return True
        return not bool(self.keep[r0:r1, c0:c1].any())


def make_border_cull(map_name, explicit=None, margin_m=30.0, enabled=True, log=print):
    if not enabled:
        return None
    path = find_border_file(map_name, explicit)
    if path is None:
        if explicit:
            log(f"Border culling: border file not found ({explicit}); rendering all tiles")
        return None
    try:
        cull = BorderTileCull(load_border_shapes(path), margin_m=margin_m)
        gap = 'footprint' if cull.gap_closed_m is None else f'gaps sealed up to {cull.gap_closed_m} m'
        log(f"Border culling: {os.path.basename(path)}, margin {margin_m:g} m ({gap})")
        return cull
    except Exception as ex:
        log(f"Border culling: could not use {os.path.basename(path)} ({ex}); rendering all tiles")
        return None

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--cache', required=True, help='Extracted map cache directory')
    ap.add_argument('--out', required=True, help='Output directory for PNG + registration JSON')
    ap.add_argument('--res', type=int, default=8192, help='Surface map resolution')
    ap.add_argument('--layer-res', type=int, default=4096, help='Interior/floor layer resolution')
    ap.add_argument('--tile', type=int, default=4096, help='Tile FBO size (4096 on desktop GPU)')
    ap.add_argument('--shadow', type=int, default=4096)
    ap.add_argument('--water-y', type=float, default=-21.6)
    ap.add_argument('--clip-y-min', type=float, default=-999.0)
    ap.add_argument('--clip-y-max', type=float, default=999.0)
    ap.add_argument('--layers', choices=['auto', 'none'], default='auto')
    ap.add_argument('--skip-surface', action='store_true', help='Skip surface PNG if already rendered')
    ap.add_argument('--prefix', default='woods_topdown')
    ap.add_argument('--tiles', action='store_true', help='Also write a tiled detail pyramid (overview + 512px tiles + <map>_tiles.json)')
    ap.add_argument('--tiles-only', action='store_true', help='Only write the tile pyramid; reuse existing surface/layer PNGs')
    ap.add_argument('--tile-size', type=int, default=512, help='Output tile size in pixels (default 512)')
    ap.add_argument('--detail-ppm', type=float, default=16.0, help='Pixels per metre of the finest tile level (default 16)')
    ap.add_argument('--surface-ppm', type=parse_surface_ppm, default=None,
                    help='Pixels per metre of the finest outdoor surface tile level (default: same as --detail-ppm). '
                         'Interior/underground floor layers always use --detail-ppm. "auto": 25 px/m on maps larger than 500 m, '
                         'full --detail-ppm on small maps (Factory, Labs, Ground Zero)')
    ap.add_argument('--levels', type=int, default=None, help='Keep only the N finest tile levels (default: all levels above the overview)')
    ap.add_argument('--overview-size', type=int, default=2048, help='Overview PNG size, 512..4096 (default 2048)')
    ap.add_argument('--tile-region', default=None, help='Only render tiles touching world region min_x,min_z,max_x,max_z (quick tests)')
    ap.add_argument('--test-bbox', default=None, help='Alias of --tile-region')
    ap.add_argument('--tile-layers', default=None, help='Comma list of layer ids to tile (default: surface and every floor layer)')
    ap.add_argument('--borders', default=None, help='Playable border JSON for tile culling (default: borders/<map>.json next to this script)')
    ap.add_argument('--border-margin', type=float, default=30.0, help='Keep detail tiles within this many metres outside the playable border (default 30)')
    ap.add_argument('--no-border-cull', action='store_true', help='Render detail tiles outside the playable border too')
    ap.add_argument('--msaa', type=int, default=4, help='Hardware MSAA samples for anti-aliased edges (default 4; 0 or 1 disables)')
    ap.add_argument('--anisotropy', type=float, default=8.0, help='Texture anisotropic filtering level (default 8; 1 disables)')
    args = ap.parse_args()

    t0 = time.time()
    os.makedirs(args.out, exist_ok=True)
    emit_progress('load', 0, 1, "loading extracted cache")
    scene = json.load(open(os.path.join(args.cache, 'scene.json')))
    xforms = np.load(os.path.join(args.cache, 'inst_xforms.npy'))
    mesh_ids = np.load(os.path.join(args.cache, 'inst_mesh_ids.npy'))

    emit_progress('load', 1, 1, f"loaded {len(mesh_ids)} instances")
    has_terrain = bool(scene['terrains'])
    indoor_border_aabb = None
    if has_terrain:
        t_min_x = min(t['pos'][0] for t in scene['terrains'])
        t_max_x = max(t['pos'][0] + t['size'][0] for t in scene['terrains'])
        t_min_z = min(t['pos'][2] for t in scene['terrains'])
        t_max_z = max(t['pos'][2] + t['size'][2] for t in scene['terrains'])
        span = max(t_max_x - t_min_x, t_max_z - t_min_z) + 20.0
        cx, cz = 0.5*(t_min_x+t_max_x), 0.5*(t_min_z+t_max_z)
        MIN_X, MAX_X = round(cx - span/2, 1), round(cx + span/2, 1)
        MIN_Z, MAX_Z = round(cz - span/2, 1), round(cz + span/2, 1)
    else:
        indoor_border_aabb = None
        bf = find_border_file(scene.get('map', args.prefix.replace('_topdown', '')), args.borders)
        if bf:
            try:
                bshapes = load_border_shapes(bf)
                if bshapes:
                    bxs = [p[0] for sh_ in bshapes for p in sh_]
                    bzs = [p[1] for sh_ in bshapes for p in sh_]
                    indoor_border_aabb = (min(bxs), max(bxs), min(bzs), max(bzs))
            except Exception:
                indoor_border_aabb = None
        if indoor_border_aabb is not None:
            bx0, bx1, bz0, bz1 = indoor_border_aabb
            span = max(bx1 - bx0, bz1 - bz0) + 24.0
            cx, cz = 0.5*(bx0+bx1), 0.5*(bz0+bz1)
        else:
            xs, zs = xforms[:,0,3], xforms[:,2,3]
            x0, x1 = float(np.percentile(xs, 1)-15), float(np.percentile(xs, 99)+15)
            z0, z1 = float(np.percentile(zs, 1)-15), float(np.percentile(zs, 99)+15)
            span = max(x1 - x0, z1 - z0) + 16.0
            cx, cz = 0.5*(x0+x1), 0.5*(z0+z1)
        MIN_X, MAX_X = round(cx - span/2, 1), round(cx + span/2, 1)
        MIN_Z, MAX_Z = round(cz - span/2, 1), round(cz + span/2, 1)
        t_min_x, t_max_x, t_min_z, t_max_z = MIN_X, MAX_X, MIN_Z, MAX_Z

    ys_all = xforms[:, 1, 3]
    Y_MIN = min(-120.0, float(np.percentile(ys_all, 0.5)) - 30.0)
    Y_MAX = max(150.0, float(np.percentile(ys_all, 99.5)) + 40.0)

    ctx = create_gl_context()
    ctx.enable(moderngl.DEPTH_TEST); ctx.disable(moderngl.CULL_FACE)

    # Hardware MSAA: draw into a multisampled framebuffer, then resolve into the readable colour/depth textures.
    MSAA = 0
    if args.msaa and args.msaa > 1:
        max_s = int(getattr(ctx, 'max_samples', 1) or 1)
        MSAA = min(int(args.msaa), max_s)
        if MSAA <= 1:
            MSAA = 0
        else:
            try:
                ctx.enable(moderngl.MULTISAMPLE)
            except Exception:
                pass
    print(("MSAA: %dx" % MSAA) if MSAA else "MSAA: off", flush=True)
    try:
        TEX_ANISO = max(1.0, min(float(args.anisotropy), float(getattr(ctx, 'max_anisotropy', 1.0) or 1.0)))
    except Exception:
        TEX_ANISO = 1.0
    print('Anisotropic filtering: %.0fx' % TEX_ANISO, flush=True)

    def make_target(w, h):
        ctex = ctx.texture((w, h), 4)
        dtex = ctx.depth_texture((w, h))
        resolve = ctx.framebuffer(color_attachments=[ctex], depth_attachment=dtex)
        if not MSAA:
            return resolve, resolve, ctex, dtex, [resolve, ctex, dtex]
        crb = ctx.renderbuffer((w, h), 4, samples=MSAA)
        drb = ctx.depth_renderbuffer((w, h), samples=MSAA)
        draw = ctx.framebuffer(color_attachments=[crb], depth_attachment=drb)
        return draw, resolve, ctex, dtex, [draw, crb, drb, resolve, ctex, dtex]

    target_cache = {'size': None, 'val': None}

    def release_cached_target():
        if target_cache['val'] is not None:
            for o in target_cache['val'][4]:
                o.release()
            target_cache['val'] = None
            target_cache['size'] = None

    def get_target(w, h):
        if target_cache['size'] != (w, h):
            release_cached_target()
            target_cache['val'] = make_target(w, h)
            target_cache['size'] = (w, h)
        return target_cache['val']

    def resolve_target(draw, resolve):
        # Colour is averaged across samples (anti-aliased edges); depth resolves from one sample, so the
        # depth readback used for AO and interior alpha stays a normal per-pixel depth.
        if draw is not resolve:
            ctx.copy_framebuffer(resolve, draw)
    prog = ctx.program(vertex_shader=MESH_VS, fragment_shader=MESH_FS)
    sprog = ctx.program(vertex_shader=SHADOW_VS, fragment_shader=SHADOW_FS)

    sun_dir = np.array([-0.55, 0.78, 0.30], dtype=np.float32); sun_dir /= np.linalg.norm(sun_dir)
    light_vp = build_sun_vp(MIN_X, MAX_X, MIN_Z, MAX_Z, sun_dir)

    # Terrain height texture for terrain-relative interior/underground slicing
    terr_h_grid = bake_terrain_height_grid(scene, args.cache, MIN_X, MAX_X, MIN_Z, MAX_Z, 512) if has_terrain else np.zeros((4, 4), dtype=np.float32)
    terr_h_tex = ctx.texture((terr_h_grid.shape[1], terr_h_grid.shape[0]), 1, terr_h_grid.tobytes(), dtype='f4')
    terr_h_tex.filter = (moderngl.LINEAR, moderngl.LINEAR)
    terr_h_tex.repeat_x = False; terr_h_tex.repeat_y = False

    gl_tex = {}
    def get_tex(png, clamp=False):
        if not png: return None
        k = (png, clamp)
        if k not in gl_tex:
            p = os.path.join(args.cache, 'tex', png)
            if not os.path.exists(p): p = os.path.join(args.cache, png)
            if not os.path.exists(p): gl_tex[k] = None; return None
            im = Image.open(p).convert('RGBA')
            t = ctx.texture(im.size, 4, im.tobytes()); t.build_mipmaps()
            t.filter = (moderngl.LINEAR_MIPMAP_LINEAR, moderngl.LINEAR)
            if TEX_ANISO > 1.0:
                try:
                    t.anisotropy = TEX_ANISO
                except Exception:
                    pass
            t.repeat_x = not clamp; t.repeat_y = not clamp
            gl_tex[k] = t
        return gl_tex[k]
    white = ctx.texture((1,1), 4, bytes([255,255,255,255]))
    ident = ctx.buffer(np.eye(4, dtype=np.float32).T.tobytes())

    terrain_draws = []
    for td in scene['terrains']:
        verts, idx = build_terrain_mesh(np.load(os.path.join(args.cache, td['height_npy'])), td['pos'], td['size'], step=2)
        vbo, ibo = ctx.buffer(verts.tobytes()), ctx.buffer(idx.tobytes())
        terrain_draws.append((
            ctx.vertex_array(prog, [(vbo,'3f 3f 2f','in_pos','in_nrm','in_uv'), (ident,'16f/i','in_model')], ibo),
            ctx.vertex_array(sprog, [(vbo,'3f 20x','in_pos'), (ident,'16f/i','in_model')], ibo),
            get_tex(td['albedo_png'], clamp=True),
        ))

    meshes_meta, mats, imats = scene['meshes'], scene['materials'], scene['inst_mats']
    for m in mats:
        av = m['avg']
        if av[0] > 0.60 and av[0] > av[1]*1.32 and abs(av[1]-av[2]) < 0.05:
            m['tex'] = None
            m['color'] = [0.40,0.33,0.25,1.0] if any(k in m['name'].lower() for k in ('log','wood','bark')) else [0.44,0.43,0.41,1.0]

    FX_WORDS = ('fog', 'shaft', 'godray', 'god_ray', 'volume', 'smoke', 'glass', 'steklo', 'puddle',
                'blood', 'splat', 'shadow', 'particle', 'flare', 'glow', 'light_', '_light', 'dust',
                'haze', 'beam', 'water', 'reflect')

    def is_fx_material(mat):
        n = str(mat.get('name', '')).lower()
        if mat.get('water'):
            return bool(mat.get('decal'))
        return any(w in n for w in FX_WORDS)

    def is_decal_material(mat):
        if mat.get('water'):
            return False
        if mat.get('decal'):
            return True
        return bool(mat.get('transparent')) and not mat.get('cutout')

    def uses_texture_alpha(mat):
        # Opaque Unity materials store smoothness in _MainTex.a, so a decal flag alone
        # must not turn that channel into opacity. Only alpha-blended materials do.
        # lab_cloths_mat is the Labs plastic sheeting; blending it turns the sheets into gray ghosts.
        n = str(mat.get('name', '')).lower()
        if n == 'lab_cloths_mat':
            return False
        return bool(mat.get('transparent')) and not mat.get('cutout')

    batches = collections.defaultdict(list)
    decal_batches = collections.defaultdict(list)
    for i in range(len(mesh_ids)):
        mid = int(mesh_ids[i]); mm = meshes_meta[mid]; W = xforms[i]
        ext = np.abs(W[:3, :3]) @ (np.array(mm['bmax']) - np.array(mm['bmin']))
        ml_n = mm['name'].lower()
        if is_oob_backdrop_mesh(ml_n, scene.get('map', '')): continue
        max_horiz = 1200.0 if any(k in ml_n for k in ('road', 'water', 'river', 'lake', 'cliff', 'mountain', 'terrain', 'floor', 'ground')) else 220.0
        if max(ext[0], ext[2]) > max_horiz or ext[1] > 140.0: continue
        cw = W[:3,:3] @ (0.5*(np.array(mm['bmin'])+np.array(mm['bmax']))) + W[:3,3]
        if cw[0] < MIN_X-25 or cw[0] > MAX_X+25 or cw[2] < MIN_Z-25 or cw[2] > MAX_Z+25: continue
        if indoor_border_aabb is not None:
            bx0, bx1, bz0, bz1 = indoor_border_aabb
            if cw[0] < bx0 - 8.0 or cw[0] > bx1 + 8.0 or cw[2] < bz0 - 8.0 or cw[2] > bz1 + 8.0: continue
        for si in range(mm['nsub']):
            mat_id = imats[i][si] if si < len(imats[i]) else imats[i][-1]
            if mat_id < 0: continue
            mat = mats[mat_id]
            if is_fx_material(mat): continue
            if is_decal_material(mat):
                decal_batches[(mid, si, mat_id)].append(i)
                continue
            batches[(mid, si, mat_id)].append(i)

    mgl = {}; draws = []; decal_draws = []
    def build_draws(src, dst):
        for (mid, si, mat_id), il in src.items():
            if mid not in mgl:
                npz = np.load(os.path.join(args.cache, 'meshes', f'm_{mid}.npz'))
                v = np.concatenate([npz['pos'], npz['nrm'], npz['uv']], axis=1).astype(np.float32)
                mgl[mid] = (ctx.buffer(v.tobytes()), ctx.buffer(npz['indices'].astype(np.uint32).tobytes()), npz['submeshes'])
            vbo, ibo, sms = mgl[mid]
            ivbo = ctx.buffer(np.ascontiguousarray(xforms[il].transpose(0,2,1)).tobytes())
            dst.append((
                ctx.vertex_array(prog, [(vbo,'3f 3f 2f','in_pos','in_nrm','in_uv'), (ivbo,'16f/i','in_model')], ibo),
                ctx.vertex_array(sprog, [(vbo,'3f 20x','in_pos'), (ivbo,'16f/i','in_model')], ibo),
                int(sms[si,0]), int(sms[si,1]), len(il), mats[mat_id], get_tex(mats[mat_id]['tex'])
            ))
    build_draws(batches, draws)
    build_draws(decal_batches, decal_draws)
    print(f"Draw batches: {len(draws)} opaque/cutout, {len(decal_draws)} decal/alpha", flush=True)

    wy = args.water_y
    wv = np.array([[t_min_x,wy,t_min_z,0,1,0,0,0],[t_max_x,wy,t_min_z,0,1,0,1,0],[t_max_x,wy,t_max_z,0,1,0,1,1],[t_min_x,wy,t_max_z,0,1,0,0,1]], dtype=np.float32)
    wvao = ctx.vertex_array(prog, [(ctx.buffer(wv.tobytes()),'3f 3f 2f','in_pos','in_nrm','in_uv'),(ident,'16f/i','in_model')], ctx.buffer(np.array([0,1,2,0,2,3], dtype=np.uint32).tobytes()))

    # Shadow map. Rebuilt per clip range so interior floors only receive shadows from geometry inside
    # their own Y range (ceilings / upper floors are clipped out of the shadow pass too).
    SHADOW_RES = max(int(args.shadow), 8192)
    sh = ctx.depth_texture((SHADOW_RES, SHADOW_RES)); sh.filter = (moderngl.NEAREST, moderngl.NEAREST)
    sh_fbo = ctx.framebuffer(depth_attachment=sh)
    sprog['u_light_vp'].write(light_vp.T.tobytes())
    sprog['u_terr_h'].value = 2
    sprog['u_terr_bounds'].value = (MIN_X, MAX_X, MIN_Z, MAX_Z)
    shadow_state = {'key': None}

    def build_shadow_map(clip_mode, clip_min, clip_max, skip_terrain=False, skip_foliage=False):
        key = (int(clip_mode), float(clip_min), float(clip_max), bool(skip_terrain), bool(skip_foliage))
        if shadow_state['key'] == key:
            return
        sh_fbo.use(); ctx.viewport = (0, 0, SHADOW_RES, SHADOW_RES); sh_fbo.clear(depth=1.0)
        sprog['u_clip_mode'].value = int(clip_mode)
        sprog['u_clip_y_min'].value = float(clip_min)
        sprog['u_clip_y_max'].value = float(clip_max)
        terr_h_tex.use(location=2)
        if not skip_terrain:
            for _, svao, _ in terrain_draws: svao.render(moderngl.TRIANGLES, instances=1)
        for _, svao, fi, ic, ni, mat, _ in draws:
            if mat['water']: continue
            if skip_foliage and mat['foliage']: continue
            svao.render(moderngl.TRIANGLES, vertices=ic, first=fi, instances=ni)
        ctx.finish()
        sh.use(location=1)
        shadow_state['key'] = key

    build_shadow_map(0, args.clip_y_min, args.clip_y_max)

    def draw_decals(skip_foliage=False):
        if not decal_draws:
            return
        prog['u_flip_v'].value = 1
        prog['u_is_water'].value = 0

        def draw_one(vao, fi, ic, ni, mat, tex):
            prog['u_is_foliage'].value = 1 if mat['foliage'] else 0
            prog['u_cutoff'].value = mat['cutoff'] if mat['cutout'] else 0.0
            col = list(mat['color'])
            if not uses_texture_alpha(mat):
                col[3] = 1.0
            prog['u_color'].value = tuple(col)
            prog['u_uv_scale'].value = tuple(mat['uv_scale']); prog['u_uv_off'].value = tuple(mat['uv_off'])
            (tex or white).use(location=0); prog['u_has_tex'].value = 1 if tex else 0
            vao.render(moderngl.TRIANGLES, vertices=ic, first=fi, instances=ni)

        # Opaque / cutout decals and plastic sheets: full opacity, depth write on, slight bias.
        ctx.disable(moderngl.BLEND)
        ctx.depth_mask = True
        prog['u_depth_bias'].value = 2e-4
        prog['u_use_alpha'].value = 0
        for vao, _, fi, ic, ni, mat, tex in decal_draws:
            if skip_foliage and mat['foliage']: continue
            if uses_texture_alpha(mat): continue
            draw_one(vao, fi, ic, ni, mat, tex)

        # Genuine alpha-blended decals only.
        ctx.enable(moderngl.BLEND)
        ctx.blend_func = (moderngl.SRC_ALPHA, moderngl.ONE_MINUS_SRC_ALPHA)
        ctx.depth_mask = False
        prog['u_depth_bias'].value = 2e-4
        prog['u_use_alpha'].value = 1
        for vao, _, fi, ic, ni, mat, tex in decal_draws:
            if skip_foliage and mat['foliage']: continue
            if not uses_texture_alpha(mat): continue
            draw_one(vao, fi, ic, ni, mat, tex)
        prog['u_depth_bias'].value = 0.0
        prog['u_use_alpha'].value = 0
        ctx.depth_mask = True
        ctx.disable(moderngl.BLEND)

    prog['u_light_vp'].write(light_vp.T.tobytes()); prog['u_sun_dir'].value = tuple(sun_dir.tolist())
    prog['u_tex'].value = 0; prog['u_shadow'].value = 1; prog['u_terr_h'].value = 2
    prog['u_terr_bounds'].value = (MIN_X, MAX_X, MIN_Z, MAX_Z)
    prog['u_depth_bias'].value = 0.0
    prog['u_use_alpha'].value = 0
    prog['u_shadows_on'].value = 1
    sh.use(location=1); terr_h_tex.use(location=2)


    def height_ao(wy_map, valid, ppm, interior_mode):
        vf = valid.astype(np.float32)
        h = np.where(valid, wy_map, 0.0).astype(np.float32)
        def local_mean(sigma_px):
            num = gaussian_filter(h, sigma=sigma_px)
            den = gaussian_filter(vf, sigma=sigma_px)
            return num / np.maximum(den, 1e-4)
        tight = local_mean(max(0.8, ppm * 0.35))
        medium = local_mean(max(1.5, ppm * 1.5))
        a1 = np.clip(tight - wy_map, 0.0, 1.5) / 1.5 * (0.54 if interior_mode else 0.46)
        a2 = np.clip(medium - wy_map, 0.0, 4.0) / 4.0 * (0.28 if interior_mode else 0.24)
        ao = (1.0 - a1) * (1.0 - a2)
        return np.where(valid, ao, 1.0)

    def render_pass(R, clip_mode, clip_min, clip_max, interior_mode=0, skip_terrain=False, skip_foliage=False, transparent_bg=False):
        T = min(args.tile, R); nt = (R + T - 1) // T
        full_rgba = np.zeros((R, R, 4), dtype=np.uint8)
        full_dep = np.ones((R, R), dtype=np.float32)
        draw_fbo, fbo, ctex, dtex, _ = get_target(T, T)
        build_shadow_map(clip_mode, clip_min, clip_max, skip_terrain, skip_foliage)
        prog['u_clip_mode'].value = clip_mode
        prog['u_interior_mode'].value = interior_mode
        prog['u_clip_y_min'].value = float(clip_min)
        prog['u_clip_y_max'].value = float(clip_max)
        dx, dz = (MAX_X - MIN_X)/nt, (MAX_Z - MIN_Z)/nt
        bg = (0.0, 0.0, 0.0, 0.0) if transparent_bg else (17/255, 19/255, 23/255, 1.0)
        for ty in range(nt):
            for tx in range(nt):
                tmax_x = MAX_X - tx*dx; tmin_x = tmax_x - dx; tmin_z = MIN_Z + ty*dz; tmax_z = tmin_z + dz
                draw_fbo.use(); ctx.viewport = (0,0,T,T); draw_fbo.clear(*bg, depth=1.0)
                prog['u_vp'].write(build_ortho_vp(tmin_x, tmax_x, tmin_z, tmax_z, Y_MIN, Y_MAX).T.tobytes())
                if not skip_terrain:
                    prog['u_flip_v'].value = 0; prog['u_is_water'].value = 0; prog['u_is_foliage'].value = 0
                    prog['u_cutoff'].value = 0.0; prog['u_color'].value = (1,1,1,1); prog['u_uv_scale'].value = (1,1); prog['u_uv_off'].value = (0,0)
                    for vao, _, tex in terrain_draws:
                        (tex or white).use(location=0); prog['u_has_tex'].value = 1 if tex else 0
                        vao.render(moderngl.TRIANGLES, instances=1)
                    if has_terrain and not any(d[5]['water'] for d in draws):
                        prog['u_is_water'].value = 1; prog['u_has_tex'].value = 0; white.use(location=0); wvao.render(moderngl.TRIANGLES, instances=1)
                prog['u_flip_v'].value = 1
                for vao, _, fi, ic, ni, mat, tex in draws:
                    if skip_foliage and mat['foliage']: continue
                    if transparent_bg and mat['water']: continue
                    prog['u_is_water'].value = 1 if mat['water'] else 0
                    prog['u_is_foliage'].value = 1 if mat['foliage'] else 0
                    prog['u_cutoff'].value = mat['cutoff'] if mat['cutout'] else 0.0
                    prog['u_color'].value = tuple(mat['color']); prog['u_uv_scale'].value = tuple(mat['uv_scale']); prog['u_uv_off'].value = tuple(mat['uv_off'])
                    (tex or white).use(location=0); prog['u_has_tex'].value = 1 if tex else 0
                    vao.render(moderngl.TRIANGLES, vertices=ic, first=fi, instances=ni)
                draw_decals(skip_foliage)
                resolve_target(draw_fbo, fbo)
                full_rgba[ty*T:(ty+1)*T, tx*T:(tx+1)*T] = np.frombuffer(ctex.read(), dtype=np.uint8).reshape(T,T,4)[::-1,:,:]
                full_dep[ty*T:(ty+1)*T, tx*T:(tx+1)*T] = np.frombuffer(dtex.read(), dtype=np.float32).reshape(T,T)[::-1,:]

        valid = full_dep < 0.9999
        wy_map = Y_MAX - full_dep * (Y_MAX - Y_MIN)
        ao = height_ao(wy_map, valid, R / (MAX_X - MIN_X), interior_mode)
        rgb = np.clip(full_rgba[:,:,:3].astype(np.float32) * ao[:,:,None], 0, 255).astype(np.uint8)
        if transparent_bg:
            alpha = np.where(valid, 255, 0).astype(np.uint8)
            return np.dstack([rgb, alpha])
        return rgb

    def render_window(level_px, px0, py0, w, h, clip_mode, clip_min, clip_max, interior_mode=0,
                      skip_terrain=False, skip_foliage=False, transparent_bg=False, halo=0):
        """Renders the pixel window [px0, px0+w) x [py0, py0+h) of a virtual level_px square image of the whole
        map bounds, with the same shading as render_pass. A halo around the window keeps the depth AO identical
        to a full-image render; only the window itself is returned."""
        span_x, span_z = MAX_X - MIN_X, MAX_Z - MIN_Z
        hx0, hy0 = max(0, px0 - halo), max(0, py0 - halo)
        hx1, hy1 = min(level_px, px0 + w + halo), min(level_px, py0 + h + halo)
        fw, fh = hx1 - hx0, hy1 - hy0
        t_max_x = MAX_X - hx0 / level_px * span_x
        t_min_x = MAX_X - hx1 / level_px * span_x
        t_min_z = MIN_Z + hy0 / level_px * span_z
        t_max_z = MIN_Z + hy1 / level_px * span_z
        draw_fbo, fbo, ctex, dtex, _ = get_target(fw, fh)
        build_shadow_map(clip_mode, clip_min, clip_max, skip_terrain, skip_foliage)
        prog['u_clip_mode'].value = clip_mode
        prog['u_interior_mode'].value = interior_mode
        prog['u_clip_y_min'].value = float(clip_min)
        prog['u_clip_y_max'].value = float(clip_max)
        bg = (0.0, 0.0, 0.0, 0.0) if transparent_bg else (17/255, 19/255, 23/255, 1.0)
        draw_fbo.use(); ctx.viewport = (0, 0, fw, fh); draw_fbo.clear(*bg, depth=1.0)
        prog['u_vp'].write(build_ortho_vp(t_min_x, t_max_x, t_min_z, t_max_z, Y_MIN, Y_MAX).T.tobytes())
        if not skip_terrain:
            prog['u_flip_v'].value = 0; prog['u_is_water'].value = 0; prog['u_is_foliage'].value = 0
            prog['u_cutoff'].value = 0.0; prog['u_color'].value = (1,1,1,1); prog['u_uv_scale'].value = (1,1); prog['u_uv_off'].value = (0,0)
            for vao, _, tex in terrain_draws:
                (tex or white).use(location=0); prog['u_has_tex'].value = 1 if tex else 0
                vao.render(moderngl.TRIANGLES, instances=1)
            if has_terrain and not any(d[5]['water'] for d in draws):
                prog['u_is_water'].value = 1; prog['u_has_tex'].value = 0; white.use(location=0); wvao.render(moderngl.TRIANGLES, instances=1)
        prog['u_flip_v'].value = 1
        for vao, _, fi, ic, ni, mat, tex in draws:
            if skip_foliage and mat['foliage']: continue
            if transparent_bg and mat['water']: continue
            prog['u_is_water'].value = 1 if mat['water'] else 0
            prog['u_is_foliage'].value = 1 if mat['foliage'] else 0
            prog['u_cutoff'].value = mat['cutoff'] if mat['cutout'] else 0.0
            prog['u_color'].value = tuple(mat['color']); prog['u_uv_scale'].value = tuple(mat['uv_scale']); prog['u_uv_off'].value = tuple(mat['uv_off'])
            (tex or white).use(location=0); prog['u_has_tex'].value = 1 if tex else 0
            vao.render(moderngl.TRIANGLES, vertices=ic, first=fi, instances=ni)
        draw_decals(skip_foliage)
        resolve_target(draw_fbo, fbo)
        rgba = np.frombuffer(ctex.read(), dtype=np.uint8).reshape(fh, fw, 4)[::-1, :, :].copy()
        dep = np.frombuffer(dtex.read(), dtype=np.float32).reshape(fh, fw)[::-1, :].copy()

        valid = dep < 0.9999
        wy_map = Y_MAX - dep * (Y_MAX - Y_MIN)
        ppm = level_px / span_x
        ao = height_ao(wy_map, valid, ppm, interior_mode)
        rgb = np.clip(rgba[:, :, :3].astype(np.float32) * ao[:, :, None], 0, 255).astype(np.uint8)
        if transparent_bg:
            alpha = np.where(valid, 255, 0).astype(np.uint8)
        else:
            alpha = np.full(valid.shape, 255, dtype=np.uint8)
        out = np.dstack([rgb, alpha])
        oy, ox = py0 - hy0, px0 - hx0
        return out[oy:oy + h, ox:ox + w]

    def render_tile_pyramid():
        tt0 = time.time()
        tile_size = max(64, int(args.tile_size))
        ov = max(512, min(int(args.overview_size), 4096))
        bounds = (MIN_X, MAX_X, MIN_Z, MAX_Z)
        span = MAX_X - MIN_X
        region = parse_region(args.tile_region if args.tile_region else args.test_bbox)
        sizes = pyramid_level_sizes(span, args.detail_ppm, ov, args.levels)
        map_name = scene.get('map', args.prefix.replace('_topdown', ''))
        surf_ppm = resolve_surface_ppm(getattr(args, 'surface_ppm', None), args.detail_ppm, span, map_name)
        surf_levels = surface_level_count(sizes, span, surf_ppm) if surf_ppm < float(args.detail_ppm) else len(sizes)
        print(f"Tile pyramid: tile {tile_size}px, overview {ov}px, levels {sizes} "
              f"(finest {sizes[-1] / span:.2f} px/m)" + (f", region {region}" if region else ""), flush=True)
        if surf_levels < len(sizes):
            print(f"Surface detail: {surf_ppm:g} px/m requested -> surface stops at z{surf_levels - 1} "
                  f"({sizes[surf_levels - 1] / span:.2f} px/m); floor layers keep all {len(sizes)} levels "
                  f"(finest {sizes[-1] / span:.2f} px/m)", flush=True)

        # Overview: reuse the 2K overview when it matches, else downscale the surface render.
        ov_file = f'{args.prefix}_overview{ov}.jpg' if ov != 2048 else f'{args.prefix}_overview2k.jpg'
        ov_path = os.path.join(args.out, ov_file)
        emit_progress('overview', 0, 1, 'preparing overview')
        if not os.path.exists(ov_path) or ov != 2048:
            save_opaque_jpeg(surf_im.resize((ov, ov), Image.Resampling.LANCZOS), ov_path)
        emit_progress('overview', 1, 1, 'overview ready')

        # Layers: surface + the floor layers recorded in <prefix>_layers.json (same clip ranges as the layer PNGs).
        specs = [('surface', 0, surface_clip_min, surface_clip_max, False, [0, 0, R, R], None)]
        lj = os.path.join(args.out, f'{args.prefix}_layers.json')
        # 'reuse' = --tiles-only with an existing _layers.json: tile the floor layers recorded there too.
        if args.layers in ('auto', 'reuse') and os.path.exists(lj):
            for e in json.load(open(lj)).get('layers', []):
                if e.get('id') == 'surface':
                    continue
                cmode = 1 if e.get('mode') == 'terrain_rel' else 0
                specs.append((e['id'], cmode, float(e.get('clip_y_min', -999)), float(e.get('clip_y_max', 999)), True,
                              e.get('pixel_rect', [0, 0, R, R]), e.get('file')))
        want = None if not args.tile_layers else {s.strip() for s in args.tile_layers.split(',') if s.strip()}
        cull = make_border_cull(map_name, args.borders, args.border_margin, not args.no_border_cull,
                                log=lambda m: print(m, flush=True))
        culled_total = 0

        manifest_path = os.path.join(args.out, f'{map_name}_tiles.json')
        old = None
        if region is not None and os.path.exists(manifest_path):
            try:
                old = json.load(open(manifest_path))
            except Exception:
                old = None
        layers_doc = {}
        halo_base = None
        def layer_sizes(lid):
            return sizes[:surf_levels] if lid == 'surface' else sizes

        def layer_tile_total(lid):
            total = 0
            for _level, L in enumerate(layer_sizes(lid)):
                rng_ = region_tile_range(region, L, tile_size, bounds)
                if rng_ is not None:
                    total += (rng_[1] - rng_[0] + 1) * (rng_[3] - rng_[2] + 1)
            return total

        for lid, cmode, cmin, cmax, transparent, prect, lfile in specs:
            if want is not None and lid not in want:
                continue
            layer_total = layer_tile_total(lid)
            layer_done = 0
            emit_progress._last = -8
            layer_label = 'surface' if lid == 'surface' else lid.replace('_', ' ')
            emit_progress('tiles', 0, layer_total, f"{layer_label}: 0 / {layer_total} tiles")
            ext = tile_ext(transparent)
            entry = {'transparent': transparent, 'ext': ext, 'pixel_rect': prect, 'levels': []}
            occ_mask = None
            if transparent:
                # Small floor overview for the zoomed-out interior view (cropped like the layer PNG).
                fo_rel = f'tiles/{lid}/overview.png'
                fo_path = os.path.join(args.out, fo_rel)
                if os.path.exists(fo_path):
                    entry['overview'] = fo_rel
                elif lfile and os.path.exists(os.path.join(args.out, lfile)):
                    os.makedirs(os.path.dirname(fo_path), exist_ok=True)
                    lim = Image.open(os.path.join(args.out, lfile)).convert('RGBA')
                    k = min(1.0, 2048.0 / max(lim.size))
                    if k < 1.0:
                        lim = lim.resize((max(1, round(lim.size[0] * k)), max(1, round(lim.size[1] * k))), Image.Resampling.LANCZOS)
                    lim.save(fo_path, optimize=True)
                    entry['overview'] = fo_rel
                occ_mask = floor_alpha_masks.get(lid)
                if occ_mask is None and 'overview' in entry:
                    occ_mask = load_occupancy_mask_from_overview(os.path.join(args.out, entry['overview']), prect, R)
            for level, L in enumerate(layer_sizes(lid)):
                tl = time.time()
                n = tile_grid(L, tile_size)
                rng = region_tile_range(region, L, tile_size, bounds)
                written = set()
                jpg_written = set()
                if region is not None and old is not None:
                    # Keep tiles from earlier runs outside this test region.
                    try:
                        prev = next(l for l in old['layers'][lid]['levels'] if int(l['size']) == L)
                        prev_jpg = set(prev.get('jpg_tiles', []))
                        for t in prev.get('tiles', []):
                            c, rr = (int(v) for v in t.split('_'))
                            if rng is None or not (rng[0] <= c <= rng[1] and rng[2] <= rr <= rng[3]):
                                prev_ext = 'jpg' if (transparent and t in prev_jpg) else old['layers'][lid].get('ext', 'png')
                                if prev_ext not in ('png', 'jpg'):
                                    prev_ext = 'png'
                                keep_ext = 'jpg' if (not transparent or prev_ext == 'jpg') else 'png'
                                keep_path = os.path.join(args.out, tile_rel_path(lid, level, c, rr, keep_ext))
                                prev_path = os.path.join(args.out, tile_rel_path(lid, level, c, rr, prev_ext))
                                if os.path.exists(prev_path):
                                    if prev_path != keep_path:
                                        with Image.open(prev_path) as previous_tile:
                                            converted = np.asarray(previous_tile.convert('RGBA'))
                                        save_tile_image(converted, keep_path, keep_ext == 'png')
                                    written.add(t)
                                    if transparent and keep_ext == 'jpg':
                                        jpg_written.add(t)
                    except Exception:
                        pass
                count = 0
                culled = 0
                occ_skipped = 0
                if rng is not None:
                    ppm = L / span
                    halo = int(math.ceil(4.0 * max(1.5, ppm * 1.5))) + 2
                    c0, c1, r0, r1 = rng
                    # Super-tile batching: render a block of tiles in one GPU pass (one shared AO halo)
                    # and save the sliced tiles on worker threads.
                    block_tiles = max(1, (4096 - 2 * min(halo, 512)) // tile_size)
                    pool = ThreadPoolExecutor(max_workers=min(12, os.cpu_count() or 8))
                    futures = []

                    save_tile = save_tile_image

                    def drain(limit):
                        nonlocal futures
                        while len(futures) > limit:
                            done, pending = wait(futures, return_when=FIRST_COMPLETED)
                            for f in done:
                                f.result()
                            futures = list(pending)

                    try:
                        for r_block in range(r0, r1 + 1, block_tiles):
                            for c_block in range(c0, c1 + 1, block_tiles):
                                keep = []
                                for row in range(r_block, min(r1, r_block + block_tiles - 1) + 1):
                                    for col in range(c_block, min(c1, c_block + block_tiles - 1) + 1):
                                        outside = cull is not None and cull.tile_outside(tile_world_rect(col, row, L, tile_size, bounds))
                                        empty_mask = not outside and occ_mask is not None and not tile_mask_occupied(occ_mask, col, row, L, tile_size)
                                        if outside or empty_mask:
                                            if outside:
                                                culled += 1
                                            else:
                                                occ_skipped += 1
                                            p_old = os.path.join(args.out, tile_rel_path(lid, level, col, row, ext))
                                            remove_tile_files(p_old)
                                            tid = f'{col}_{row}'
                                            written.discard(tid)
                                            jpg_written.discard(tid)
                                            layer_done += 1
                                            continue
                                        keep.append((col, row))
                                if not keep:
                                    emit_progress._last = layer_done
                                    emit_progress('tiles', layer_done, layer_total, f"{layer_label}: {layer_done} / {layer_total} tiles")
                                    continue
                                rects = [(col, row) + tuple(tile_pixel_rect(col, row, L, tile_size)) for col, row in keep]
                                bx0 = min(rc[2] for rc in rects)
                                by0 = min(rc[3] for rc in rects)
                                bx1 = max(rc[2] + rc[4] for rc in rects)
                                by1 = max(rc[3] + rc[5] for rc in rects)
                                block_img = render_window(L, bx0, by0, bx1 - bx0, by1 - by0, cmode, cmin, cmax,
                                                          interior_mode=1 if (transparent or surface_is_ground) else 0,
                                                          skip_terrain=transparent, skip_foliage=transparent,
                                                          transparent_bg=transparent, halo=halo)
                                for col, row, x0, y0, w, h in rects:
                                    t = block_img[y0 - by0:y0 - by0 + h, x0 - bx0:x0 - bx0 + w].copy()
                                    tid = f'{col}_{row}'
                                    if tile_is_empty(t, transparent):
                                        p_old = os.path.join(args.out, tile_rel_path(lid, level, col, row, ext))
                                        remove_tile_files(p_old)
                                        written.discard(tid)
                                        jpg_written.discard(tid)
                                        layer_done += 1
                                        continue
                                    t_ext = tile_save_ext(t, transparent)
                                    rel = tile_rel_path(lid, level, col, row, t_ext)
                                    p = os.path.join(args.out, rel)
                                    os.makedirs(os.path.dirname(p), exist_ok=True)
                                    futures.append(pool.submit(save_tile, t, p, t_ext == 'png'))
                                    written.add(tid)
                                    if transparent and t_ext == 'jpg':
                                        jpg_written.add(tid)
                                    else:
                                        jpg_written.discard(tid)
                                    count += 1
                                    layer_done += 1
                                    drain(128)
                                emit_progress._last = layer_done
                                emit_progress('tiles', layer_done, layer_total, f"{layer_label}: {layer_done} / {layer_total} tiles")
                        drain(0)
                    finally:
                        pool.shutdown(wait=True)
                # Remove leftover tiles in the other format (or removed tiles on full renders) from earlier runs.
                level_dir = os.path.join(args.out, 'tiles', lid, f'z{level}')
                if os.path.isdir(level_dir):
                    for name in os.listdir(level_dir):
                        stem, suffix = os.path.splitext(name)
                        parts = stem.split('_')
                        if suffix in ('.png', '.jpg') and len(parts) == 2 and all(part.isdigit() for part in parts):
                            if stem in written:
                                want_suffix = '.jpg' if (not transparent or stem in jpg_written) else '.png'
                                if suffix != want_suffix:
                                    remove_file(os.path.join(level_dir, name))
                            elif region is None:
                                remove_file(os.path.join(level_dir, name))
                lvl_doc = {
                    'level': level, 'size': L, 'cols': n, 'rows': n,
                    'pixels_per_meter': round(L / span, 4),
                    'tiles': sorted(written, key=lambda s: tuple(int(v) for v in s.split('_'))),
                }
                if transparent and jpg_written:
                    lvl_doc['jpg_tiles'] = sorted(jpg_written, key=lambda s: tuple(int(v) for v in s.split('_')))
                entry['levels'].append(lvl_doc)
                culled_total += culled
                notes = []
                if cull is not None:
                    notes.append(f"{culled} outside border")
                if occ_skipped:
                    notes.append(f"{occ_skipped} empty by mask")
                if transparent and jpg_written:
                    notes.append(f"{len(jpg_written)} opaque JPG")
                skip_note = f" ({', '.join(notes)})" if notes else ""
                print(f"  {lid} z{level} ({L}px, {L / span:.2f} px/m): {count} tiles written, {len(written)} listed{skip_note}, {time.time() - tl:.1f}s", flush=True)
            emit_progress('tiles', layer_total, layer_total, f"{layer_label}: {layer_total} / {layer_total} tiles")
            if lid == 'surface':
                stale = remove_deeper_level_dirs(args.out, 'surface', len(entry['levels']))
                if stale:
                    print(f"  surface: removed stale deeper zoom folders {', '.join(stale)}", flush=True)
            layers_doc[lid] = entry
        if old is not None:
            for lid, e in old.get('layers', {}).items():
                layers_doc.setdefault(lid, e)
        doc = build_tiles_manifest(map_name, tile_size, ov_file, ov, f'{args.prefix}_{R}_registration.json', bounds,
                                   args.detail_ppm, layers_doc, region if old is None and region is not None else None)
        doc['registration']['width'] = R; doc['registration']['height'] = R
        if 'surface' in layers_doc and layers_doc['surface'].get('levels'):
            doc['surface_pixels_per_meter'] = layers_doc['surface']['levels'][-1].get('pixels_per_meter')
        if old is not None and region is not None:
            doc.pop('partial_region', None)
        json.dump(doc, open(manifest_path, 'w'), indent=1)
        remove_file(alternate_image_path(ov_path))
        print(f"Saved tile manifest {manifest_path} ({time.time() - tt0:.1f}s)", flush=True)
        emit_progress('done', 1, 1, "tile pyramid saved")

    # 1. Surface pass
    R = args.res
    # For fully indoor maps (Factory, Labs, The Labyrinth), detect playable floors upfront so the surface pass renders
    # a cutaway of the main ground floor instead of the roof.
    indoor_floors = None
    surface_clip_min, surface_clip_max = args.clip_y_min, args.clip_y_max
    surface_interior_mode = 0
    surface_is_ground = False
    # Some outdoor maps (such as Ground Zero) also have no Unity terrain; keep their full surface view.
    if not has_terrain and canonical_indoor_map(scene.get('map', '')) is not None and args.clip_y_min <= -900.0 and args.clip_y_max >= 900.0:
        indoor_floors = detect_indoor_floors(xforms, mesh_ids, meshes_meta, scene.get('map', ''))
        surface_clip_min, surface_clip_max = pick_indoor_ground_floor(indoor_floors)
        surface_interior_mode = 1
        surface_is_ground = True
        print(f"Indoor map surface cutaway: Y {surface_clip_min:.1f}..{surface_clip_max:.1f}m (from {len(indoor_floors)} playable floors)", flush=True)

    tiled_output = bool(args.tiles or args.tiles_only)
    ov_size = max(512, min(int(args.overview_size), 4096))
    alternate_surface = None
    if tiled_output:
        # Tiled maps only need the overview image (e.g. 2048px); skip the redundant 8192px legacy render.
        ov_file = f'{args.prefix}_overview{ov_size}.jpg' if ov_size != 2048 else f'{args.prefix}_overview2k.jpg'
        ov_path = os.path.join(args.out, ov_file)
        surface_meta_file = ov_file
        if (args.tiles_only or args.skip_surface) and os.path.exists(ov_path):
            with Image.open(ov_path) as existing_ov:
                surf_im = existing_ov.convert('RGB')
            print(f"Reused existing overview {ov_path}", flush=True)
            emit_progress('render', 1, 1, "reused existing surface")
        else:
            emit_progress('render', 0, 1, "rendering surface overview")
            surf_rgb = render_pass(ov_size, 0, surface_clip_min, surface_clip_max, interior_mode=surface_interior_mode, skip_terrain=False, skip_foliage=surface_is_ground, transparent_bg=False)
            surf_im = Image.fromarray(surf_rgb, 'RGB')
            save_opaque_jpeg(surf_im, ov_path)
            remove_file(alternate_image_path(ov_path))
            print(f"Rendered surface overview {ov_path} ({ov_size}x{ov_size}) in {time.time()-t0:.1f}s", flush=True)
            emit_progress('render', 1, 1, "surface rendered")
    else:
        png_path = os.path.join(args.out, f'{args.prefix}_{R}.png')
        ov2k_path = os.path.join(args.out, f'{args.prefix}_overview2k.png')
        surface_meta_file = os.path.basename(png_path)
        alternate_surface = alternate_image_path(png_path)
        reuse_path = png_path if os.path.exists(png_path) else alternate_surface
        if not (args.skip_surface and os.path.exists(reuse_path)):
            emit_progress('render', 0, 1, "rendering surface")
            surf_rgb = render_pass(R, 0, surface_clip_min, surface_clip_max, interior_mode=surface_interior_mode, skip_terrain=False, skip_foliage=surface_is_ground, transparent_bg=False)
            surf_im = Image.fromarray(surf_rgb, 'RGB')
            save_image_file(surf_im, png_path, compress_level=6)
            save_image_file(surf_im.resize((2048, 2048), Image.Resampling.LANCZOS), ov2k_path)
            print(f"Rendered surface {png_path} ({R}x{R}) in {time.time()-t0:.1f}s", flush=True)
            emit_progress('render', 1, 1, "surface rendered")
        else:
            with Image.open(reuse_path) as existing_surface:
                surf_im = existing_surface.convert('RGB')
            if reuse_path != png_path:
                save_image_file(surf_im, png_path, compress_level=6)
            if not os.path.exists(ov2k_path):
                save_image_file(surf_im.resize((2048, 2048), Image.Resampling.LANCZOS), ov2k_path)
            print(f"Reused existing surface {reuse_path}", flush=True)
            emit_progress('render', 1, 1, "reused existing surface")

    reg = {
        'map': scene.get('map', 'woods'), 'width': R, 'height': R,
        'pixels_per_meter': round(R / (MAX_X - MIN_X), 6),
        'world_bounds': {'min_x': MIN_X, 'max_x': MAX_X, 'min_z': MIN_Z, 'max_z': MAX_Z, 'y_min': round(Y_MIN, 1), 'y_max': round(Y_MAX, 1)},
        'orientation': {'north': '-Z (top, py=0)', 'west': '+X (left, px=0)',
                        'world_to_pixel': {'px': '(max_x - world_x)/(max_x - min_x)*width', 'py': '(world_z - min_z)/(max_z - min_z)*height'}},
        'render_seconds': round(time.time() - t0, 2),
        'render_version': RENDER_VERSION,
    }
    json.dump(reg, open(os.path.join(args.out, f'{args.prefix}_{R}_registration.json'), 'w'), indent=2)

    # 2. Automatic Interior / Floor / Underground layers
    if args.tiles_only and os.path.exists(os.path.join(args.out, f'{args.prefix}_layers.json')):
        args.layers = 'reuse'
    layers_meta = [{
        'id': 'surface', 'name': 'Surface', 'file': surface_meta_file,
        'mode': 'surface', 'res': R, 'pixel_rect': [0, 0, R, R],
        'player_y_min': -999.0, 'player_y_max': 999.0, 'footprints': []
    }]
    preview_tiles = [] if tiled_output else [('Surface', surf_im.resize((512, 512), Image.Resampling.LANCZOS))]
    floor_alpha_masks = {}

    if args.layers == 'auto':
        LR = min(args.layer_res, R, 2048) if tiled_output else min(args.layer_res, R)
        layer_specs = []
        if has_terrain:
            # Terrain-relative layers work cleanly across hillsides & valleys
            layer_specs = [
                ('underground', 'Underground', 1, -45.0, -0.75, -45.0, -1.2),
                ('floor_1', 'Interior Floor 1', 1, 0.05, 2.65, -0.8, 2.7),
                ('floor_2', 'Interior Floor 2', 1, 2.85, 5.85, 2.7, 5.9),
                ('floor_3', 'Interior Floor 3', 1, 6.05, 9.25, 5.9, 9.5),
            ]
        else:
            # Indoor / multi-story maps (Factory, Labs, Labyrinth)
            floors = indoor_floors if indoor_floors is not None else detect_indoor_floors(xforms, mesh_ids, meshes_meta, scene.get('map', ''))
            py_ranges = make_contiguous_floor_ranges(floors)
            print(f"Detected {len(floors)} indoor floor Y-slices: {floors} (player ranges: {py_ranges})", flush=True)
            for idx, ((ylo, yhi), (pymin, pymax)) in enumerate(zip(floors, py_ranges)):
                layer_specs.append((f'floor_{idx+1}', f'Floor {idx+1} (Y {ylo:.1f}..{yhi:.1f}m)', 0, ylo, yhi, pymin, pymax))

        for layer_index, (lid, lname, cmode, cmin, cmax, pymin, pymax) in enumerate(layer_specs):
            tl = time.time()
            emit_progress('floors', layer_index, len(layer_specs), f"rendering {lname}")
            rgba = render_pass(LR, cmode, cmin, cmax, interior_mode=1, skip_terrain=True, skip_foliage=True, transparent_bg=True)
            alpha = rgba[:, :, 3]
            nz_frac = float(np.count_nonzero(alpha > 16)) / float(LR * LR)
            if nz_frac < 0.00015:
                print(f"  Skipped empty layer {lid} (coverage {nz_frac*100:.4f}%)", flush=True)
                continue
            ys_nz, xs_nz = np.where(alpha > 16)
            x0, x1 = int(xs_nz.min()), int(xs_nz.max()) + 1
            y0, y1 = int(ys_nz.min()), int(ys_nz.max()) + 1
            cropped = Image.fromarray(rgba[y0:y1, x0:x1], 'RGBA')
            if tiled_output:
                # Save directly as the floor overview (<= 2048px) and keep the full alpha for pre-GPU tile culling.
                lfile = f'tiles/{lid}/overview.png'
                lpath = os.path.join(args.out, lfile)
                os.makedirs(os.path.dirname(lpath), exist_ok=True)
                cropped.save(lpath, optimize=True)
                floor_alpha_masks[lid] = build_occupancy_mask(alpha, margin_px=3)
            else:
                lfile = f'{args.prefix}_layer_{lid}.png'
                lpath = os.path.join(args.out, lfile)
                cropped.save(lpath, optimize=True)
            scale = R / float(LR)
            prect = [int(round(x0 * scale)), int(round(y0 * scale)), int(round((x1 - x0) * scale)), int(round((y1 - y0) * scale))]
            fps = extract_footprints(alpha, MIN_X, MAX_X, MIN_Z, MAX_Z)
            layers_meta.append({
                'id': lid, 'name': lname, 'file': lfile,
                'mode': 'terrain_rel' if cmode == 1 else 'abs_y',
                'clip_y_min': cmin, 'clip_y_max': cmax,
                'player_y_min': pymin, 'player_y_max': pymax,
                'layer_res': LR, 'pixel_rect': prect,
                'coverage_pct': round(nz_frac * 100.0, 3),
                'footprints': fps,
            })
            if not tiled_output:
                # Composite over darkened surface for legacy contact-sheet preview
                base_s = surf_im.resize((512, 512), Image.Resampling.LANCZOS).point(lambda v: int(v * 0.30)).convert('RGBA')
                lay_s = Image.fromarray(rgba, 'RGBA').resize((512, 512), Image.Resampling.LANCZOS)
                preview_tiles.append((lname, Image.alpha_composite(base_s, lay_s).convert('RGB')))
            print(f"  Rendered layer {lid} ({cropped.size[0]}x{cropped.size[1]}, cov={nz_frac*100:.2f}%, {len(fps)} footprints) in {time.time()-tl:.1f}s", flush=True)

        emit_progress('floors', len(layer_specs), len(layer_specs), "floor layers rendered")

        # Save layers JSON (+ contact sheet preview for legacy non-tiled renders only)
        layers_doc = {
            'map': scene.get('map', 'woods'),
            'render_version': RENDER_VERSION,
            'surface_is_ground': bool(surface_is_ground),
            'registration': os.path.basename(os.path.join(args.out, f'{args.prefix}_{R}_registration.json')),
            'world_bounds': reg['world_bounds'],
            'width': R, 'height': R,
            'layers': layers_meta,
        }
        layers_json_path = os.path.join(args.out, f'{args.prefix}_layers.json')
        json.dump(layers_doc, open(layers_json_path, 'w'), indent=2)

        if not tiled_output:
            cols = min(3, len(preview_tiles))
            rows = (len(preview_tiles) + cols - 1) // cols
            sheet = Image.new('RGB', (cols * 512, rows * 512), (16, 18, 22))
            sdraw = ImageDraw.Draw(sheet)
            for idx, (lbl, tile) in enumerate(preview_tiles):
                cx_i, cy_i = (idx % cols) * 512, (idx // cols) * 512
                sheet.paste(tile, (cx_i, cy_i))
                sdraw.rectangle([cx_i, cy_i, cx_i + 320, cy_i + 26], fill=(0, 0, 0))
                sdraw.text((cx_i + 8, cy_i + 6), f"{scene.get('map','').upper()} — {lbl}", fill=(255, 255, 255))
            sheet_path = os.path.join(args.out, f'{args.prefix}_layers_preview.png')
            sheet.save(sheet_path, optimize=True)
            print(f"Saved layers JSON + preview: {sheet_path} (total {time.time()-t0:.1f}s)", flush=True)
        else:
            print(f"Saved layers JSON: {layers_json_path} (total {time.time()-t0:.1f}s)", flush=True)

    try:
        if args.tiles or args.tiles_only:
            render_tile_pyramid()
        if alternate_surface:
            remove_file(alternate_surface)
    finally:
        release_cached_target()
        ctx.release()

if __name__ == '__main__':
    main()
