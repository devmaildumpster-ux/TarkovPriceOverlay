"""Hardware-GPU ModernGL orthographic top-down renderer (Windows WGL GPU + Linux EGL fallback).
Supports full surface maps AND automatic interior floor / underground slicing (--layers auto):
- Outdoor terrain maps: terrain-relative Y slicing (underground, floor_1, floor_2, floor_3) so roofs
  are removed across uneven hillsides without cutting off hills.
- Indoor / multi-story maps (Factory, Labs, End of the Line): auto-detected absolute-Y floor slabs.
Outputs cropped transparent RGBA layer PNGs + <prefix>_layers.json (Y ranges, pixel_rect, XZ footprints)
+ 2K overview + layers contact-sheet preview.
"""
import os, sys, json, time, math, argparse, collections, platform, threading, re
from concurrent.futures import ThreadPoolExecutor, wait, FIRST_COMPLETED
import numpy as np
from PIL import Image, ImageDraw
from scipy.ndimage import gaussian_filter, label as nd_label, maximum_filter, distance_transform_edt
import moderngl


PROGRESS_PREFIX = '@@PROGRESS'
RENDER_VERSION = 6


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
uniform int u_has_terrain;
uniform vec4 u_water_clip;
uniform int u_use_alpha; uniform int u_shadows_on;
uniform int u_clip_mode; // 0 = abs world Y, 1 = terrain-relative Y
uniform int u_interior_mode; // 0 = outdoor sunlit, 1 = interior/underground cut (no roof shadow, brighter fill)
uniform int u_hide_up_faces; // 1 = drop upward faces of sealed fake-room shells so their footprint stays empty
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
        if (u_has_terrain == 1) {
            // Only allow sea/water meshes to extend past coastal terrain edges, never past dry inland edges.
            if (v_world_pos.x < u_water_clip.x || v_world_pos.x > u_water_clip.y ||
                v_world_pos.z < u_water_clip.z || v_world_pos.z > u_water_clip.w) discard;
        }
        float w1 = sin(v_world_pos.x * 0.55 + v_world_pos.z * 0.35) * 0.018;
        float w2 = cos(v_world_pos.x * 0.24 - v_world_pos.z * 0.62) * 0.012;
        float rip = w1 + w2;
        vec3 base_w = vec3(0.20, 0.32, 0.36);
        f_color = vec4(clamp(base_w + vec3(rip*0.7, rip*0.95, rip), 0.0, 1.0), 1.0);
        return;
    }
    vec3 N = normalize(v_world_nrm);
    if (u_interior_mode == 1 && N.y < -0.35) discard;
    if (u_hide_up_faces == 1 && normalize(v_world_nrm).y > 0.5) discard;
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


AO_QUAD_VS = """
#version 330
in vec2 in_pos;
out vec2 v_uv;
void main() {
    v_uv = in_pos * 0.5 + 0.5;
    gl_Position = vec4(in_pos, 0.0, 1.0);
}
"""

AO_EXTRACT_FS = """
#version 330
uniform sampler2D u_depth;
uniform ivec2 u_src_size;
uniform int u_step;
uniform float u_y_min;
uniform float u_y_max;
out vec4 f_out;
void main() {
    ivec2 base = ivec2(gl_FragCoord.xy) * u_step;
    float h_sum = 0.0;
    float v_sum = 0.0;
    float cnt = float(u_step * u_step);
    float y_span = u_y_max - u_y_min;
    for (int dy = 0; dy < u_step; ++dy) {
        int sy = min(base.y + dy, u_src_size.y - 1);
        for (int dx = 0; dx < u_step; ++dx) {
            int sx = min(base.x + dx, u_src_size.x - 1);
            float d = texelFetch(u_depth, ivec2(sx, sy), 0).r;
            if (d < 0.9999) {
                h_sum += (u_y_max - d * y_span);
                v_sum += 1.0;
            }
        }
    }
    f_out = vec4(h_sum / cnt, v_sum / cnt, 0.0, 1.0);
}
"""

AO_DOWN_FS = """
#version 330
uniform sampler2D u_src;
uniform ivec2 u_src_size;
uniform int u_step;
out vec4 f_out;
void main() {
    ivec2 base = ivec2(gl_FragCoord.xy) * u_step;
    vec2 acc = vec2(0.0);
    float cnt = float(u_step * u_step);
    for (int dy = 0; dy < u_step; ++dy) {
        int sy = min(base.y + dy, u_src_size.y - 1);
        for (int dx = 0; dx < u_step; ++dx) {
            int sx = min(base.x + dx, u_src_size.x - 1);
            acc += texelFetch(u_src, ivec2(sx, sy), 0).rg;
        }
    }
    f_out = vec4(acc / cnt, 0.0, 1.0);
}
"""

AO_BLUR_FS = """
#version 330
in vec2 v_uv;
uniform sampler2D u_src;
uniform vec2 u_dir;
uniform float u_sigma;
uniform int u_radius;
out vec4 f_out;
void main() {
    float inv2s2 = -0.5 / max(u_sigma * u_sigma, 1e-6);
    vec2 acc = texture(u_src, v_uv).rg;
    float wsum = 1.0;
    for (int i = 1; i <= u_radius; ++i) {
        float w = exp(float(i * i) * inv2s2);
        vec2 off = float(i) * u_dir;
        acc += w * (texture(u_src, clamp(v_uv + off, vec2(0.0), vec2(1.0))).rg
                  + texture(u_src, clamp(v_uv - off, vec2(0.0), vec2(1.0))).rg);
        wsum += 2.0 * w;
    }
    f_out = vec4(acc / wsum, 0.0, 1.0);
}
"""

AO_COMP_FS = """
#version 330
uniform sampler2D u_color;
uniform sampler2D u_depth;
uniform sampler2D u_tight;
uniform sampler2D u_med;
uniform ivec2 u_src_size;
uniform ivec2 u_crop_off;
uniform vec2 u_tight_span;
uniform vec2 u_med_span;
uniform float u_y_min;
uniform float u_y_max;
uniform int u_interior_mode;
uniform int u_transparent_bg;
uniform int u_wall_radius;
out vec4 f_color;
void main() {
    ivec2 oc = ivec2(gl_FragCoord.xy);
    int x_gl = u_crop_off.x + oc.x;
    int y_gl = (u_src_size.y - 1) - (u_crop_off.y + oc.y);
    vec4 col = texelFetch(u_color, ivec2(x_gl, y_gl), 0);
    float dep = texelFetch(u_depth, ivec2(x_gl, y_gl), 0).r;
    bool valid = dep < 0.9999;
    float y_span = u_y_max - u_y_min;
    float wy = u_y_max - dep * y_span;
    vec2 pos = vec2(float(x_gl) + 0.5, float(y_gl) + 0.5);
    vec2 t_hv = texture(u_tight, clamp(pos / u_tight_span, vec2(0.0), vec2(1.0))).rg;
    vec2 m_hv = texture(u_med, clamp(pos / u_med_span, vec2(0.0), vec2(1.0))).rg;
    float tight = t_hv.r / max(t_hv.g, 1e-4);
    float med = m_hv.r / max(m_hv.g, 1e-4);
    float a1 = clamp(tight - wy, 0.0, 1.5) / 1.5 * ((u_interior_mode == 1) ? 0.54 : 0.46);
    float a2 = clamp(med - wy, 0.0, 4.0) / 4.0 * ((u_interior_mode == 1) ? 0.28 : 0.24);
    float ao = valid ? (1.0 - a1) * (1.0 - a2) : 1.0;
    vec3 rgb = clamp(col.rgb * ao, 0.0, 1.0);
    float wall_fill = 0.0;
    if (u_interior_mode == 1 && m_hv.g > 0.02) {
        int wr = clamp(u_wall_radius, 1, 5);
        float max_wy = -1e9;
        for (int dy = -5; dy <= 5; ++dy) {
            if (dy < -wr || dy > wr) continue;
            int sy = clamp(y_gl + dy, 0, u_src_size.y - 1);
            for (int dx = -5; dx <= 5; ++dx) {
                if (dx < -wr || dx > wr) continue;
                if (dx * dx + dy * dy > wr * wr + 1) continue;
                int sx = clamp(x_gl + dx, 0, u_src_size.x - 1);
                float nd = texelFetch(u_depth, ivec2(sx, sy), 0).r;
                if (nd < 0.9999) {
                    max_wy = max(max_wy, u_y_max - nd * y_span);
                }
            }
        }
        float wall_self = valid ? smoothstep(0.95, 1.35, wy - med) : 0.0;
        float wall_near = smoothstep(1.05, 1.45, max_wy - med);
        // Seal hollow thick masonry wall cavities (transparent pixels flanked on opposite sides by cut walls)
        // without bleeding outside building exteriors.
        float cavity = 0.0;
        if (!valid && u_transparent_bg == 1) {
            int cr = wr * 2 + 2;
            bool l_hit = false, r_hit = false, u_hit = false, d_hit = false;
            for (int k = 1; k <= 14; ++k) {
                if (k > cr) break;
                float dl = texelFetch(u_depth, ivec2(clamp(x_gl - k, 0, u_src_size.x - 1), y_gl), 0).r;
                if (dl < 0.9999 && (u_y_max - dl * y_span) - med > 1.05) l_hit = true;
                float dr = texelFetch(u_depth, ivec2(clamp(x_gl + k, 0, u_src_size.x - 1), y_gl), 0).r;
                if (dr < 0.9999 && (u_y_max - dr * y_span) - med > 1.05) r_hit = true;
                float du = texelFetch(u_depth, ivec2(x_gl, clamp(y_gl - k, 0, u_src_size.y - 1)), 0).r;
                if (du < 0.9999 && (u_y_max - du * y_span) - med > 1.05) u_hit = true;
                float dd = texelFetch(u_depth, ivec2(x_gl, clamp(y_gl + k, 0, u_src_size.y - 1)), 0).r;
                if (dd < 0.9999 && (u_y_max - dd * y_span) - med > 1.05) d_hit = true;
            }
            if ((l_hit && r_hit) || (u_hit && d_hit)) cavity = 1.0;
        }
        float wall_s = max(max(wall_self * 0.90, wall_near * 0.82), cavity * 0.92);
        wall_fill = max(wall_near, cavity);
        rgb = mix(rgb, vec3(0.055, 0.063, 0.078), wall_s);
    }
    float alpha = (u_transparent_bg == 1) ? ((valid || wall_fill > 0.5) ? 1.0 : 0.0) : 1.0;
    f_color = vec4(rgb, alpha);
}
"""

WALL_CUT_VS = """
#version 330
in vec3 in_pos; in mat4 in_model;
out vec3 v_wp;
void main() {
    v_wp = (in_model * vec4(in_pos, 1.0)).xyz;
}
"""

WALL_CUT_GS = """
#version 330
layout(triangles) in;
layout(triangle_strip, max_vertices = 4) out;
in vec3 v_wp[];
uniform mat4 u_vp;
uniform sampler2D u_terr_h;
uniform int u_clip_mode;
uniform vec4 u_terr_bounds;
uniform float u_cut_y;
uniform float u_y_lo;
uniform float u_y_hi;
uniform int u_deep_mode;
uniform float u_stroke_half;

float ref_y_of(vec3 p) {
    if (u_clip_mode == 1) {
        vec2 tuv = vec2(
            clamp((p.x - u_terr_bounds.x) / max(u_terr_bounds.y - u_terr_bounds.x, 1.0), 0.0, 1.0),
            clamp((p.z - u_terr_bounds.z) / max(u_terr_bounds.w - u_terr_bounds.z, 1.0), 0.0, 1.0)
        );
        return p.y - texture(u_terr_h, tuv).r;
    }
    return p.y;
}

void main() {
    vec3 p0 = v_wp[0], p1 = v_wp[1], p2 = v_wp[2];
    vec3 n = cross(p1 - p0, p2 - p0);
    float nlen = length(n);
    if (nlen < 1e-4) return;
    // Only steep architectural walls (skip flat floors, roofs, ramps, terrain)
    if (abs(n.y) / nlen > 0.35) return;

    float r0 = ref_y_of(p0), r1 = ref_y_of(p1), r2 = ref_y_of(p2);
    float rmin = min(r0, min(r1, r2));
    float rmax = max(r0, max(r1, r2));
    float cut_y = u_cut_y;
    if (u_deep_mode == 1) {
        // Deep underground slices (e.g. Reserve bunkers): cut any tall vertical wall inside [u_y_lo, u_y_hi]
        if (rmax < u_y_lo || rmin > u_y_hi) return;
        if (rmax - rmin < 1.2) return;
        cut_y = 0.5 * (max(rmin, u_y_lo) + min(rmax, u_y_hi));
    } else {
        if (rmax - rmin < 0.45) return;
        if (rmin >= cut_y || rmax <= cut_y) return;
    }

    vec3 pts[3];
    int cnt = 0;
    vec3 vp[3] = vec3[3](p0, p1, p2);
    float vr[3] = float[3](r0, r1, r2);
    for (int i = 0; i < 3; ++i) {
        int j = (i + 1) % 3;
        float ri = vr[i] - cut_y;
        float rj = vr[j] - cut_y;
        if ((ri < 0.0 && rj >= 0.0) || (ri >= 0.0 && rj < 0.0)) {
            float t = ri / (ri - rj);
            pts[cnt++] = mix(vp[i], vp[j], clamp(t, 0.0, 1.0));
        }
    }
    if (cnt < 2) return;
    vec3 a = pts[0], b = pts[1];
    vec2 d = b.xz - a.xz;
    float dlen = length(d);
    if (dlen < 0.08) return;
    vec2 dir = d / dlen;
    vec2 perp = vec2(-dir.y, dir.x) * u_stroke_half;
    vec2 ext = dir * (u_stroke_half * 0.55);
    vec2 a0 = a.xz - ext, b0 = b.xz + ext;

    // Place stroke at top of slice so it cleanly wins depth over floor/trim without clipping out of ortho range
    float ya = (u_deep_mode == 1) ? (a.y + 0.05) : (a.y + (u_y_hi - cut_y) + 0.04);
    float yb = (u_deep_mode == 1) ? (b.y + 0.05) : (b.y + (u_y_hi - cut_y) + 0.04);

    gl_Position = u_vp * vec4(a0.x - perp.x, ya, a0.y - perp.y, 1.0); EmitVertex();
    gl_Position = u_vp * vec4(a0.x + perp.x, ya, a0.y + perp.y, 1.0); EmitVertex();
    gl_Position = u_vp * vec4(b0.x - perp.x, yb, b0.y - perp.y, 1.0); EmitVertex();
    gl_Position = u_vp * vec4(b0.x + perp.x, yb, b0.y + perp.y, 1.0); EmitVertex();
    EndPrimitive();
}
"""

WALL_CUT_FS = """
#version 330
out vec4 f_color;
void main() {
    f_color = vec4(0.055, 0.063, 0.080, 1.0);
}
"""

NO_WALL_CUT_RE = re.compile(
    r'(tree|bark|trunk|bush|pine|birch|spruce|fir|shrub|plant|foliage|branch|leaf|leaves|grass|'
    r'fence|wire|pole|lamp|post|sign|car_|_car|vaz|gaz_|kamaz|ural|uaz|btr|tank|bus_|truck|van_|vehicle|wheel|'
    r'rock|cliff|stone|trash|garbage|debris|barrel|box_|crate|pallet|sandbag|tent|umbrella|'
    r'chair|table|bed_|sofa|desk|shelf|locker|cabinet|fridge|monitor|pipe|cable|curtain|cloth|flag|banner|'
    r'terrain|ground|road|sidewalk|asphalt|courtyard|plaza|pavement|water|sea|ocean)',
    re.I,
)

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
        if not valid.all():
            _, inds = distance_transform_edt(~valid, return_indices=True)
            grid[~valid] = grid[inds[0][~valid], inds[1][~valid]]
    else:
        grid[:] = 0.0
    return grid

INDOOR_MAP_MAX_FLOOR_Y = {
    'factory': 9.5,
    'labs': 6.5,
    'the-labyrinth': 6.5,
}
OUTDOOR_ABS_FLOOR_MAX_Y = {
    'interchange': 40.5,
}
OUTDOOR_EXPLICIT_FLOORS = {
    # Interchange's mall sits on flat absolute elevations over a Unity terrain pit carved down to Y=9.25m:
    # Garage (~21.3m, ceiling ~25.3m), Mall Floor 1 (~27.1m, ceiling ~34.0m), Mall Floor 2 (~36.5m, roof ~41.9m).
    'interchange': [
        ('underground', 'Underground (Garage)', 20.4, 24.4, -5.0, 25.0),
        ('floor_1', 'Floor 1 (Mall 1st)', 26.0, 30.2, 25.0, 34.0),
        ('floor_2', 'Floor 2 (Mall 2nd)', 35.5, 39.2, 34.0, 42.5),
    ],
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

def uses_absolute_floor_layers(map_name, has_terrain):
    if not has_terrain:
        return True
    key = ''.join(ch for ch in str(map_name or '').strip().lower() if ch.isalnum())
    return key in OUTDOOR_ABS_FLOOR_MAX_Y

def indoor_max_floor_y(map_name):
    cm = canonical_indoor_map(map_name)
    if cm:
        return INDOOR_MAP_MAX_FLOOR_Y.get(cm)
    key = ''.join(ch for ch in str(map_name or '').strip().lower() if ch.isalnum())
    return OUTDOOR_ABS_FLOOR_MAX_Y.get(key)

def is_sealed_fake_room_mesh(mesh_name, map_name):
    """True for Factory basement 'fake room' shells: sealed, inaccessible volumes whose rubble floor sits at the
    same height and uses the same texture as the walkable basement corridors. Their upward floor faces are
    dropped so the footprint renders empty (black), while their walls still draw the outline."""
    ml = str(mesh_name or '').lower()
    return canonical_indoor_map(map_name) == 'factory' and 'fake_rooms' in ml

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
    cm = canonical_indoor_map(map_name)
    # Keep geometry from just below the floor to ~2.1m above it so ceilings, arched tunnel roofs
    # and overhead pipes are cut away. On Labyrinth, arched collector tunnels curve down to ~1.85m.
    headroom = 1.65 if cm == 'the-labyrinth' else 2.10
    specs = []
    for i, py in enumerate(peaks):
        y_lo = py - 0.45
        sub_lo = None
        if i == 0:
            # Include stepped sub-floors (Labyrinth collector rooms ~0.8m below main corridors,
            # and Ground Zero underground roads/tunnels ~2.5m below the lower west street).
            sub_span = 1.5 if cm is not None else 3.2
            sub_ys = ys[(ys < py - 0.35) & (ys >= py - sub_span)]
            if len(sub_ys):
                sub_lo = float(np.percentile(sub_ys, 5))
                y_lo = min(y_lo, max(py - sub_span, sub_lo - 0.35))
        y_hi = min(py + headroom, peaks[i+1] - 0.35) if i + 1 < len(peaks) else py + headroom
        if i == 0 and cm is None and sub_lo is not None and sub_lo < py - 1.5:
            # Keep the underground tunnel ceiling (~4m above the road) cut away while showing both the tunnel and lower street.
            y_hi = min(y_hi, sub_lo + 3.85)
        if y_hi - y_lo < 1.2:
            y_hi = y_lo + 1.8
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


RESUME_FILE = '.tiles_resume.json'


def _atomic_tmp_path(path):
    return f"{path}.tmp.{os.getpid()}.{threading.get_ident()}"


def save_json_atomic(doc, path, indent=2):
    os.makedirs(os.path.dirname(path) or '.', exist_ok=True)
    tmp = _atomic_tmp_path(path)
    try:
        with open(tmp, 'w', encoding='utf-8') as f:
            json.dump(doc, f, indent=indent)
        os.replace(tmp, path)
    except Exception:
        remove_file(tmp)
        raise


def save_opaque_jpeg(im, path):
    tmp = _atomic_tmp_path(path)
    try:
        (im if im.mode == 'RGB' else im.convert('RGB')).save(tmp, format='JPEG', quality=92, subsampling=0)
        os.replace(tmp, path)
    except Exception:
        remove_file(tmp)
        raise


def save_image_file(im, path, compress_level=None):
    if path.lower().endswith('.jpg'):
        save_opaque_jpeg(im, path)
    else:
        tmp = _atomic_tmp_path(path)
        try:
            if compress_level is not None:
                im.save(tmp, format='PNG', compress_level=compress_level)
            else:
                im.save(tmp, format='PNG', optimize=True)
            os.replace(tmp, path)
        except Exception:
            remove_file(tmp)
            raise


def save_tile_image(arr, path, transparent):
    im = Image.fromarray(arr, 'RGBA')
    if not transparent or path.lower().endswith('.jpg'):
        save_opaque_jpeg(im, path)
    else:
        tmp = _atomic_tmp_path(path)
        try:
            im.save(tmp, format='PNG', compress_level=4)
            os.replace(tmp, path)
        except Exception:
            remove_file(tmp)
            raise
    remove_file(alternate_image_path(path))


def remove_tile_files(path):
    remove_file(path)
    remove_file(alternate_image_path(path))


def is_valid_tile_file(path):
    """Fast completeness check for a JPEG or PNG tile (non-empty + valid header & end-of-file marker)."""
    try:
        st = os.stat(path)
        if st.st_size < 16:
            return False
        low = path.lower()
        with open(path, 'rb') as f:
            head = f.read(16)
            f.seek(max(0, st.st_size - 16))
            tail = f.read(16)
        if low.endswith('.jpg') or low.endswith('.jpeg'):
            return head.startswith(b'\xff\xd8') and tail.rstrip(b'\x00').endswith(b'\xff\xd9')
        if low.endswith('.png'):
            return head.startswith(b'\x89PNG\r\n\x1a\n') and b'IEND' in tail
        return False
    except OSError:
        return False


def find_existing_tile(out_dir, lid, level, col, row, transparent):
    """Returns (ext, full_path) if a complete tile already exists on disk for (col, row), else None."""
    exts = ('png', 'jpg') if transparent else ('jpg', 'png')
    for ext in exts:
        p = os.path.join(out_dir, tile_rel_path(lid, level, col, row, ext))
        if is_valid_tile_file(p):
            return ext, p
    return None


def downsample_tile_quad(out_dir, lid, child_level, child_size, parent_size, col, row, tile_size,
                         transparent, child_written, child_jpg, bg=(17, 19, 23)):
    """Builds one parent tile (col, row) at parent_size by 2x2 box-downsampling its up to 4 child tiles.
    Returns RGBA uint8 array (h, w, 4), or None when all children are empty / missing."""
    px0, py0, pw, ph = tile_pixel_rect(col, row, parent_size, tile_size)
    cx0, cy0 = px0 * 2, py0 * 2
    cw = min(child_size - cx0, pw * 2)
    ch = min(child_size - cy0, ph * 2)
    if cw <= 0 or ch <= 0:
        return None
    present = []
    for dy in (0, 1):
        crow = row * 2 + dy
        for dx in (0, 1):
            ccol = col * 2 + dx
            cid = f'{ccol}_{crow}'
            if cid in child_written:
                cext = 'jpg' if (not transparent or cid in child_jpg) else 'png'
                cpath = os.path.join(out_dir, tile_rel_path(lid, child_level, ccol, crow, cext))
                if os.path.exists(cpath):
                    present.append((dx, dy, cpath))
    if not present:
        return None
    if transparent:
        canvas = np.zeros((ch, cw, 4), dtype=np.uint8)
    else:
        canvas = np.empty((ch, cw, 4), dtype=np.uint8)
        canvas[:, :, 0] = bg[0]
        canvas[:, :, 1] = bg[1]
        canvas[:, :, 2] = bg[2]
        canvas[:, :, 3] = 255
    for dx, dy, cpath in present:
        ox, oy = dx * tile_size, dy * tile_size
        if ox >= cw or oy >= ch:
            continue
        with Image.open(cpath) as cim:
            if transparent:
                carr = np.asarray(cim.convert('RGBA'), dtype=np.uint8)
                rh = min(carr.shape[0], ch - oy)
                rw = min(carr.shape[1], cw - ox)
                canvas[oy:oy + rh, ox:ox + rw] = carr[:rh, :rw]
            else:
                carr = np.asarray(cim.convert('RGB'), dtype=np.uint8)
                rh = min(carr.shape[0], ch - oy)
                rw = min(carr.shape[1], cw - ox)
                canvas[oy:oy + rh, ox:ox + rw, :3] = carr[:rh, :rw]
                canvas[oy:oy + rh, ox:ox + rw, 3] = 255
    if not transparent and cw == pw * 2 and ch == ph * 2:
        rgb = canvas[:, :, :3].astype(np.uint16)
        down_rgb = ((rgb[0::2, 0::2] + rgb[0::2, 1::2] + rgb[1::2, 0::2] + rgb[1::2, 1::2] + 2) >> 2).astype(np.uint8)
        out = np.empty((ph, pw, 4), dtype=np.uint8)
        out[:, :, :3] = down_rgb
        out[:, :, 3] = 255
    else:
        out = np.asarray(Image.fromarray(canvas, 'RGBA').resize((pw, ph), Image.Resampling.BOX), dtype=np.uint8)
    if tile_is_empty(out, transparent, bg=bg):
        return None
    return out


def incomplete_surface_coverage(lsizes, tile_size, outer_level, finest_idx, level_results):
    """Finds surface tiles with any culled/missing finest descendant, including holes below complete child tiles."""
    result = {finest_idx: set()}
    known = {finest_idx: level_results[finest_idx][1]}
    n_cache = {lv: tile_grid(lsizes[lv], tile_size) for lv in range(outer_level, finest_idx + 1)}
    for lv in range(finest_idx - 1, outer_level - 1, -1):
        child = known[lv + 1]
        parents = set()
        for tid in child:
            c, r = map(int, tid.split('_'))
            parents.add((c // 2, r // 2))
        known[lv] = (level_results[lv][1] if lv in level_results
                     else {f'{c}_{r}' for c, r in parents})
        cn = n_cache[lv + 1]
        bad = set()
        for c, r in parents:
            incomplete = False
            for dy in (0, 1):
                for dx in (0, 1):
                    cc, rr = c * 2 + dx, r * 2 + dy
                    if cc >= cn or rr >= cn:
                        continue
                    cid = f'{cc}_{rr}'
                    if cid not in child or cid in result[lv + 1]:
                        incomplete = True
            if incomplete:
                bad.add(f'{c}_{r}')
        result[lv] = bad
    return result


def fill_intermediate_outer_tiles(out_dir, lid, lsizes, tile_size, outer_level, finest_idx, level_results,
                                  incomplete, overview_path=None, max_workers=1):
    """Fills culled areas inside intermediate surface tiles from the coarse outer level, keeping existing detail."""
    outer_w = level_results[outer_level][1]
    overview = None
    if overview_path and os.path.exists(overview_path):
        with Image.open(overview_path) as im:
            overview = im.convert('RGB')

    def read_tile(lv, c, r):
        found = find_existing_tile(out_dir, lid, lv, c, r, False)
        if found is None:
            raise FileNotFoundError(os.path.join(out_dir, tile_rel_path(lid, lv, c, r, 'jpg')))
        with Image.open(found[1]) as im:
            return im.convert('RGB')

    total = 0
    for lv in range(outer_level + 1, finest_idx):
        written = level_results[lv][1]
        todo = sorted(written & incomplete[lv], key=lambda t: tuple(map(int, t.split('_'))))
        shift = lv - outer_level
        factor = 1 << shift

        def fill_one(tid, lv=lv, shift=shift, factor=factor):
            c, r = map(int, tid.split('_'))
            ac, ar = c >> shift, r >> shift
            current = read_tile(lv, c, r)
            w, h = current.size
            x0, y0 = c * tile_size, r * tile_size
            if f'{ac}_{ar}' in outer_w:
                coarse = read_tile(outer_level, ac, ar)
                fill = coarse.transform(
                    (w, h), Image.Transform.AFFINE,
                    (1.0 / factor, 0, x0 / factor - ac * tile_size,
                     0, 1.0 / factor, y0 / factor - ar * tile_size),
                    resample=Image.Resampling.BILINEAR)
            elif overview is not None:
                scale = overview.width / float(lsizes[lv])
                fill = overview.transform(
                    (w, h), Image.Transform.AFFINE,
                    (scale, 0, x0 * scale, 0, scale, y0 * scale),
                    resample=Image.Resampling.BILINEAR)
            else:
                return 0

            arr = np.asarray(current).copy()
            src = np.asarray(fill)

            def paint(z, cc, rr):
                cid = f'{cc}_{rr}'
                if cid in level_results[z][1]:
                    if z == finest_idx or cid not in incomplete[z]:
                        return
                    n = tile_grid(lsizes[z + 1], tile_size)
                    for dy in (0, 1):
                        for dx in (0, 1):
                            nc, nr = cc * 2 + dx, rr * 2 + dy
                            if nc < n and nr < n:
                                paint(z + 1, nc, nr)
                    return
                depth = z - lv
                size = tile_size / float(1 << depth)
                ax = int(round((cc - (c << depth)) * size))
                ay = int(round((rr - (r << depth)) * size))
                bx = int(round((cc - (c << depth) + 1) * size))
                by = int(round((rr - (r << depth) + 1) * size))
                # Remove the one-pixel fringe blended with the dark filler by downsampling/JPEG.
                ax0 = max(0, ax - (1 if ax > 0 else 0))
                ay0 = max(0, ay - (1 if ay > 0 else 0))
                bx0 = min(w, bx + (1 if bx < tile_size else 0))
                by0 = min(h, by + (1 if by < tile_size else 0))
                if bx0 > ax0 and by0 > ay0:
                    arr[ay0:by0, ax0:bx0] = src[ay0:by0, ax0:bx0]

            paint(lv, c, r)
            rgba = np.empty((h, w, 4), dtype=np.uint8)
            rgba[:, :, :3] = arr
            rgba[:, :, 3] = 255
            save_tile_image(rgba, os.path.join(out_dir, tile_rel_path(lid, lv, c, r, 'jpg')), False)
            return 1

        with ThreadPoolExecutor(max_workers=max_workers) as pool:
            total += sum(pool.map(fill_one, todo))
    return total


def format_eta(seconds):
    """Short human ETA string like '42s', '3m 15s', or '1h 12m'."""
    s = max(0, int(round(float(seconds))))
    if s < 60:
        return f"{s}s"
    m, sec = divmod(s, 60)
    if m < 60:
        return f"{m}m {sec:02d}s"
    h, m = divmod(m, 60)
    return f"{h}h {m:02d}m"


def batch_world_aabb(pos, xf):
    """Computes world-space (min_x, max_x, min_y, max_y, min_z, max_z) for a mesh with N 4x4 instance transforms."""
    pmin = pos.min(axis=0)
    pmax = pos.max(axis=0)
    corners = np.array(
        [[x, y, z] for x in (pmin[0], pmax[0]) for y in (pmin[1], pmax[1]) for z in (pmin[2], pmax[2])],
        dtype=np.float32,
    )
    wc = np.einsum('nij,kj->nki', xf[:, :3, :3], corners) + xf[:, None, :3, 3]
    bmin = wc.min(axis=(0, 1))
    bmax = wc.max(axis=(0, 1))
    return (float(bmin[0]), float(bmax[0]), float(bmin[1]), float(bmax[1]), float(bmin[2]), float(bmax[2]))


def make_resume_key(map_name, tile_size, detail_ppm, surf_ppm, sizes, surf_levels, bounds):
    return {
        'version': 1,
        'render_version': RENDER_VERSION,
        'map': str(map_name),
        'tile_size': int(tile_size),
        'detail_ppm': round(float(detail_ppm), 4),
        'surface_ppm': round(float(surf_ppm), 4),
        'sizes': [int(v) for v in sizes],
        'surf_levels': int(surf_levels),
        'world_bounds': [round(float(v), 2) for v in bounds],
    }


def load_resume_state(out_dir, expected_key):
    path = os.path.join(out_dir, RESUME_FILE)
    if not os.path.exists(path):
        return None
    try:
        doc = json.load(open(path, 'r', encoding='utf-8'))
        for k, v in expected_key.items():
            if doc.get(k) != v:
                return None
        if not isinstance(doc.get('layers'), dict):
            return None
        return doc
    except Exception:
        return None


def can_resume_prejournal(out_dir, prefix, reg_res, map_name, bounds):
    """True when an interrupted pre-journal render in out_dir has no final manifest yet, matching bounds, and compatible render_version."""
    if os.path.exists(os.path.join(out_dir, f'{map_name}_tiles.json')):
        return False
    reg_path = os.path.join(out_dir, f'{prefix}_{reg_res}_registration.json')
    if not os.path.exists(reg_path):
        return False
    try:
        reg = json.load(open(reg_path, 'r', encoding='utf-8'))
        wb = reg.get('world_bounds') or {}
        old_b = [round(float(wb.get(k, 1e9)), 2) for k in ('min_x', 'max_x', 'min_z', 'max_z')]
        cur_b = [round(float(v), 2) for v in bounds]
        if old_b != cur_b:
            return False
        # Do not mix tiles rendered before and after a rendering change, indoors or outdoors.
        if int(reg.get('render_version', 1)) != RENDER_VERSION:
            return False
        return True
    except Exception:
        return False


def find_prejournal_done_blocks(out_dir, lid, finest_level, blocks, block_tiles, transparent, later_layer_has_tiles):
    """Infers completed finest-level blocks from an interrupted pre-journal run (which rendered blocks in row-major order).
    Returns a set of (c_block, r_block) keys strictly before the last written frontier block (or all blocks if a later layer started)."""
    level_dir = os.path.join(out_dir, 'tiles', lid, f'z{finest_level}')
    if not os.path.isdir(level_dir):
        return set()
    # Single os.scandir pass (avoids 20,000+ file opens); validate only candidate frontier tiles.
    candidates = {}
    with os.scandir(level_dir) as it:
        for ent in it:
            name = ent.name
            stem, suffix = os.path.splitext(name)
            if suffix not in ('.jpg', '.png'):
                continue
            parts = stem.split('_')
            if len(parts) == 2 and parts[0].isdigit() and parts[1].isdigit():
                try:
                    if ent.stat().st_size >= 16:
                        candidates[(int(parts[0]), int(parts[1]))] = ent.path
                except OSError:
                    pass
    if not candidates:
        return set()
    if later_layer_has_tiles:
        return {(cb, rb) for cb, rb, _ in blocks}
    # Reverse-scan blocks to find the last block in row-major order that has a valid tile on disk.
    last_idx = -1
    for idx in range(len(blocks) - 1, -1, -1):
        _, _, keep = blocks[idx]
        if any(coord in candidates and is_valid_tile_file(candidates[coord]) for coord in keep):
            last_idx = idx
            break
    if last_idx <= 0:
        return set()
    return {(blocks[i][0], blocks[i][1]) for i in range(last_idx)}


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
    ap.add_argument('--no-resume', action='store_true', help='Re-render all tiles from scratch instead of resuming a partial run')
    ap.add_argument('--cpu-ao', action='store_true', help='Use legacy CPU scipy height AO instead of GPU AO')
    ap.add_argument('--profile-blocks', type=int, default=0, help='Stop after N finest-level GPU blocks and print timing breakdown')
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

    # GPU-accelerated height AO pipeline (eliminates CPU scipy gaussian_filter + depth/halo readback).
    ao_quad_vbo = ctx.buffer(np.array([-1.0, -1.0, 3.0, -1.0, -1.0, 3.0], dtype=np.float32).tobytes())
    ao_extract_prog = ctx.program(vertex_shader=AO_QUAD_VS, fragment_shader=AO_EXTRACT_FS)
    ao_down_prog = ctx.program(vertex_shader=AO_QUAD_VS, fragment_shader=AO_DOWN_FS)
    ao_blur_prog = ctx.program(vertex_shader=AO_QUAD_VS, fragment_shader=AO_BLUR_FS)
    ao_comp_prog = ctx.program(vertex_shader=AO_QUAD_VS, fragment_shader=AO_COMP_FS)
    ao_extract_vao = ctx.vertex_array(ao_extract_prog, [(ao_quad_vbo, '2f', 'in_pos')])
    ao_down_vao = ctx.vertex_array(ao_down_prog, [(ao_quad_vbo, '2f', 'in_pos')])
    ao_blur_vao = ctx.vertex_array(ao_blur_prog, [(ao_quad_vbo, '2f', 'in_pos')])
    ao_comp_vao = ctx.vertex_array(ao_comp_prog, [(ao_quad_vbo, '2f', 'in_pos')])
    ao_cache = {}  # key -> (tex, fbo)

    def get_ao_buf(slot, w, h, components=2, dtype='f4'):
        key = (slot, w, h, components, dtype)
        cur = ao_cache.get(slot)
        if cur is not None and cur[0] == key:
            return cur[1], cur[2]
        if cur is not None:
            for obj in (cur[2], cur[1]):
                try:
                    obj.release()
                except Exception:
                    pass
        tex = ctx.texture((w, h), components, dtype=dtype)
        tex.filter = (moderngl.LINEAR, moderngl.LINEAR)
        tex.repeat_x = False
        tex.repeat_y = False
        fbo = ctx.framebuffer(color_attachments=[tex])
        ao_cache[slot] = (key, tex, fbo)
        return tex, fbo

    def release_ao_cache():
        for _, tex, fbo in list(ao_cache.values()):
            for obj in (fbo, tex):
                try:
                    obj.release()
                except Exception:
                    pass
        ao_cache.clear()

    def run_ao_blur(src_tex, w, h, sigma_eff, slot_tmp, slot_out):
        radius = max(1, min(32, int(math.ceil(3.5 * sigma_eff))))
        tmp_tex, tmp_fbo = get_ao_buf(slot_tmp, w, h, 2, 'f4')
        out_tex, out_fbo = get_ao_buf(slot_out, w, h, 2, 'f4')
        ao_blur_prog['u_src'].value = 0
        ao_blur_prog['u_sigma'].value = float(sigma_eff)
        ao_blur_prog['u_radius'].value = int(radius)
        # Horizontal pass
        tmp_fbo.use(); ctx.viewport = (0, 0, w, h)
        src_tex.use(location=0)
        ao_blur_prog['u_dir'].value = (1.0 / float(w), 0.0)
        ao_blur_vao.render(moderngl.TRIANGLES, vertices=3)
        # Vertical pass
        out_fbo.use(); ctx.viewport = (0, 0, w, h)
        tmp_tex.use(location=0)
        ao_blur_prog['u_dir'].value = (0.0, 1.0 / float(h))
        ao_blur_vao.render(moderngl.TRIANGLES, vertices=3)
        return out_tex

    def gpu_height_ao_crop(ctex, dtex, fw, fh, ox, oy, w, h, ppm, interior_mode, transparent_bg):
        sigma_t = max(0.8, ppm * 0.35)
        sigma_m = max(1.5, ppm * 1.5)
        k1 = max(1, int(sigma_t // 3.5))
        tw1 = max(1, (fw + k1 - 1) // k1)
        th1 = max(1, (fh + k1 - 1) // k1)
        k2_target = max(1, int(sigma_m // 3.5))
        k2_rel = max(1, k2_target // k1)
        k2 = k1 * k2_rel
        tw2 = max(1, (tw1 + k2_rel - 1) // k2_rel)
        th2 = max(1, (th1 + k2_rel - 1) // k2_rel)

        ctx.disable(moderngl.DEPTH_TEST)
        ctx.disable(moderngl.BLEND)
        try:
            # 1. Extract (h, vf) from depth into (tw1, th1)
            t_src, t_src_fbo = get_ao_buf('t_src', tw1, th1, 2, 'f4')
            t_src_fbo.use(); ctx.viewport = (0, 0, tw1, th1)
            dtex.use(location=0)
            ao_extract_prog['u_depth'].value = 0
            ao_extract_prog['u_src_size'].value = (fw, fh)
            ao_extract_prog['u_step'].value = k1
            ao_extract_prog['u_y_min'].value = float(Y_MIN)
            ao_extract_prog['u_y_max'].value = float(Y_MAX)
            ao_extract_vao.render(moderngl.TRIANGLES, vertices=3)

            # 2. Downsample to (tw2, th2) for medium blur
            if k2_rel > 1:
                m_src, m_src_fbo = get_ao_buf('m_src', tw2, th2, 2, 'f4')
                m_src_fbo.use(); ctx.viewport = (0, 0, tw2, th2)
                t_src.use(location=0)
                ao_down_prog['u_src'].value = 0
                ao_down_prog['u_src_size'].value = (tw1, th1)
                ao_down_prog['u_step'].value = k2_rel
                ao_down_vao.render(moderngl.TRIANGLES, vertices=3)
            else:
                m_src = t_src

            # 3. Separable Gaussian blurs
            t_blur = run_ao_blur(t_src, tw1, th1, sigma_t / float(k1), 't_tmp', 't_out')
            m_blur = run_ao_blur(m_src, tw2, th2, sigma_m / float(k2), 'm_tmp', 'm_out')

            # 4. Composite + crop + vertical flip into (w, h) RGBA8
            out_tex, out_fbo = get_ao_buf('comp_out', w, h, 4, 'f1')
            out_fbo.use(); ctx.viewport = (0, 0, w, h)
            ctex.use(location=0)
            dtex.use(location=1)
            t_blur.use(location=2)
            m_blur.use(location=3)
            ao_comp_prog['u_color'].value = 0
            ao_comp_prog['u_depth'].value = 1
            ao_comp_prog['u_tight'].value = 2
            ao_comp_prog['u_med'].value = 3
            ao_comp_prog['u_src_size'].value = (fw, fh)
            ao_comp_prog['u_crop_off'].value = (ox, oy)
            ao_comp_prog['u_tight_span'].value = (float(tw1 * k1), float(th1 * k1))
            ao_comp_prog['u_med_span'].value = (float(tw2 * k2), float(th2 * k2))
            ao_comp_prog['u_y_min'].value = float(Y_MIN)
            ao_comp_prog['u_y_max'].value = float(Y_MAX)
            ao_comp_prog['u_interior_mode'].value = int(interior_mode)
            ao_comp_prog['u_transparent_bg'].value = 1 if transparent_bg else 0
            ao_comp_prog['u_wall_radius'].value = max(1, min(5, int(round(ppm * 0.10))))
            ao_comp_vao.render(moderngl.TRIANGLES, vertices=3)

            # Rebind shadow & terrain textures on units 1 & 2 for subsequent mesh draws
            sh.use(location=1)
            terr_h_tex.use(location=2)
            return np.frombuffer(out_tex.read(), dtype=np.uint8).reshape(h, w, 4).copy()
        finally:
            ctx.enable(moderngl.DEPTH_TEST)
    prog = ctx.program(vertex_shader=MESH_VS, fragment_shader=MESH_FS)
    sprog = ctx.program(vertex_shader=SHADOW_VS, fragment_shader=SHADOW_FS)
    wprog = ctx.program(vertex_shader=WALL_CUT_VS, geometry_shader=WALL_CUT_GS, fragment_shader=WALL_CUT_FS)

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
    def is_overlay_decal(mat):
        # Only the game's decal shaders use _MainTex.a as coverage regardless of its range.
        # Some ordinary opaque meshes also have "decal" in their material name.
        sh = str(mat.get('shader', '')).lower()
        # Vertex-painted ground and road surfaces are real geometry; their texture alpha is not coverage.
        return 'decal' in sh and 'vert paint' not in sh and not mat.get('water')

    for m in mats:
        av = m['avg']
        if is_overlay_decal(m) and m.get('tex'):
            continue  # keep the decal's alpha mask
        if av[0] > 0.60 and av[0] > av[1]*1.32 and abs(av[1]-av[2]) < 0.05:
            m['tex'] = None
            m['color'] = [0.40,0.33,0.25,1.0] if any(k in m['name'].lower() for k in ('log','wood','bark')) else [0.44,0.43,0.41,1.0]

    FX_WORDS = ('fog', 'shaft', 'godray', 'god_ray', 'volume', 'smoke', 'glass', 'steklo', 'puddle',
                'blood', 'splat', 'shadow', 'shdw', 'bevel', 'decal_light', 'light_round',
                'particle', 'flare', 'glow', 'light_', '_light', 'dust',
                'haze', 'beam', 'water', 'reflect', 'gizmo', 'navmesh', 'trigger', 'collider')

    def is_fx_material(mat):
        n = str(mat.get('name', '')).lower()
        sh = str(mat.get('shader', '')).lower()
        if mat.get('water'):
            return bool(mat.get('decal'))
        if is_overlay_decal(mat):
            # Water, shadow, normal-only and albedo-less decals have no useful color on a top-down map.
            if any(w in sh for w in ('shadow', 'normal', 'water', 'particle', 'additive')):
                return True
            if not mat.get('tex'):
                return True
        if 'particles/' in sh or sh.startswith('shadow'):
            return True
        if any(w in n for w in FX_WORDS):
            return True
        avg = mat.get('avg')
        if (not mat.get('shader') or is_overlay_decal(mat)) and avg and len(avg) >= 3 and 0.35 <= avg[0] <= 0.65 and 0.35 <= avg[1] <= 0.65 and avg[2] >= 0.80:
            # Tangent-space normal-map-only decal (e.g. City_Bevel_Decal)
            return True
        col = mat.get('color')
        if mat.get('decal') and col and len(col) >= 4 and col[3] <= 0.02:
            return True
        return False

    def is_decal_material(mat):
        if mat.get('water'):
            return False
        sh = str(mat.get('shader', '')).lower()
        # Vertex-painted ground/road/tarmac surfaces are real opaque geometry, not alpha decals.
        if 'vert paint' in sh:
            return False
        if mat.get('decal'):
            return True
        return bool(mat.get('transparent')) and not mat.get('cutout')

    _tex_alpha_cache = {}
    def tex_alpha_stats(png):
        if not png:
            return None
        if png in _tex_alpha_cache:
            return _tex_alpha_cache[png]
        p = os.path.join(args.cache, 'tex', png)
        ans = None
        if os.path.exists(p):
            try:
                with Image.open(p) as im:
                    if 'A' in im.getbands():
                        alpha = im.getchannel('A')
                        lo, hi = alpha.getextrema()
                        clear = sum(alpha.histogram()[:16]) / float(im.width * im.height)
                        ans = (lo, hi, clear)
            except Exception:
                ans = None
        _tex_alpha_cache[png] = ans
        return ans

    def tex_has_real_alpha(png):
        st = tex_alpha_stats(png)
        return bool(st and st[0] <= 8 and st[1] >= 240 and st[2] >= 0.15)

    def uses_texture_alpha(mat):
        # Opaque Unity materials store smoothness in _MainTex.a, so a decal flag alone
        # must not turn that channel into opacity.
        # lab_cloths_mat is the Labs plastic sheeting; blending it turns the sheets into gray ghosts.
        n = str(mat.get('name', '')).lower()
        if n == 'lab_cloths_mat':
            return False
        sh = str(mat.get('shader', '')).lower()
        if 'vert paint' in sh:
            return False
        st = tex_alpha_stats(mat.get('tex')) if mat.get('decal') or is_overlay_decal(mat) else None
        if is_overlay_decal(mat) and st is not None:
            # Includes faint decals whose maximum alpha never reaches 240.
            return True
        if bool(mat.get('cutout')):
            return False
        if bool(mat.get('transparent')):
            return True
        if bool(mat.get('decal')) and tex_has_real_alpha(mat.get('tex')):
            return True
        # Faded cutout decals and caches extracted before shader names were stored.
        if bool(mat.get('decal')) and st is not None and st[0] <= 8 and st[1] > 15 and st[2] >= 0.15:
            if ('cutout' in sh or 'transparent cutoff' in sh):
                return True
            if not sh and any(w in n for w in ('road_marking', 'road_traces', 'track_decal', 'mold_decal', '_decal_')):
                return True
        return False

    batches = collections.defaultdict(list)
    decal_batches = collections.defaultdict(list)
    for i in range(len(mesh_ids)):
        mid = int(mesh_ids[i]); mm = meshes_meta[mid]; W = xforms[i]
        ext = np.abs(W[:3, :3]) @ (np.array(mm['bmax']) - np.array(mm['bmin']))
        ml_n = mm['name'].lower()
        if is_oob_backdrop_mesh(ml_n, scene.get('map', '')): continue
        if any(k in ml_n for k in ('corpse_', 'zombie_', 'dead_body')): continue
        if any(k in ml_n for k in ('water', 'sea', 'ocean', 'river', 'lake')):
            max_horiz = 5000.0
        elif any(k in ml_n for k in ('road', 'cliff', 'mountain', 'terrain', 'floor', 'ground', 'courtyard', 'sidewalk', 'plaza', 'pavement', 'asphalt')):
            max_horiz = 1200.0
        else:
            max_horiz = 260.0
        if max(ext[0], ext[2]) > max_horiz or ext[1] > 140.0: continue
        cw = W[:3,:3] @ (0.5*(np.array(mm['bmin'])+np.array(mm['bmax']))) + W[:3,3]
        hx, hz = 0.5 * ext[0], 0.5 * ext[2]
        if cw[0] + hx < MIN_X-25 or cw[0] - hx > MAX_X+25 or cw[2] + hz < MIN_Z-25 or cw[2] - hz > MAX_Z+25: continue
        if indoor_border_aabb is not None:
            bx0, bx1, bz0, bz1 = indoor_border_aabb
            if cw[0] < bx0 - 8.0 or cw[0] > bx1 + 8.0 or cw[2] < bz0 - 8.0 or cw[2] > bz1 + 8.0: continue
        for si in range(mm['nsub']):
            mat_id = imats[i][si] if si < len(imats[i]) else imats[i][-1]
            if mat_id < 0: continue
            mat = mats[mat_id]
            if is_fx_material(mat): continue
            if is_overlay_decal(mat):
                decal_batches[(mid, si, mat_id)].append(i)
                continue
            if is_decal_material(mat):
                decal_batches[(mid, si, mat_id)].append(i)
                continue
            batches[(mid, si, mat_id)].append(i)

    mgl = {}; draws = []; decal_draws = []; wall_cut_draws = []
    fake_room_vaos = set()
    def build_draws(src, dst):
        for (mid, si, mat_id), il in src.items():
            if mid not in mgl:
                npz = np.load(os.path.join(args.cache, 'meshes', f'm_{mid}.npz'))
                pos = npz['pos']
                v = np.concatenate([pos, npz['nrm'], npz['uv']], axis=1).astype(np.float32)
                mgl[mid] = (ctx.buffer(v.tobytes()), ctx.buffer(npz['indices'].astype(np.uint32).tobytes()), npz['submeshes'], pos)
            vbo, ibo, sms, pos = mgl[mid]
            xf = xforms[il]
            aabb = batch_world_aabb(pos, xf)
            ivbo = ctx.buffer(np.ascontiguousarray(xf.transpose(0,2,1)).tobytes())
            mat = mats[mat_id]
            tex = get_tex(mat['tex'])
            col = list(mat['color'])
            use_ta = uses_texture_alpha(mat)
            col_decal = tuple(col if use_ta else (col[0], col[1], col[2], 1.0))
            dst.append((
                ctx.vertex_array(prog, [(vbo,'3f 3f 2f','in_pos','in_nrm','in_uv'), (ivbo,'16f/i','in_model')], ibo),
                ctx.vertex_array(sprog, [(vbo,'3f 20x','in_pos'), (ivbo,'16f/i','in_model')], ibo),
                int(sms[si,0]), int(sms[si,1]), len(il), mat, tex, aabb,
                1 if mat['water'] else 0,
                1 if mat['foliage'] else 0,
                float(mat['cutoff']) if mat['cutout'] else 0.0,
                tuple(mat['color']),
                col_decal,
                tuple(mat['uv_scale']),
                tuple(mat['uv_off']),
                tex or white,
                1 if tex else 0,
                use_ta,
            ))
            if is_sealed_fake_room_mesh(meshes_meta[mid]['name'], scene.get('map', '')):
                fake_room_vaos.add(id(dst[-1][0]))
            if dst is draws and not mat['water'] and not mat['foliage'] and not mat['cutout'] and not mat['transparent']:
                m_nm = meshes_meta[mid]['name']
                mat_nm = mat.get('name', '')
                if not NO_WALL_CUT_RE.search(m_nm) and not NO_WALL_CUT_RE.search(mat_nm):
                    wvao_i = ctx.vertex_array(wprog, [(vbo, '3f 20x', 'in_pos'), (ivbo, '16f/i', 'in_model')], ibo)
                    wall_cut_draws.append((wvao_i, int(sms[si,0]), int(sms[si,1]), len(il), aabb))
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
        for d in draws:
            if d[8]: continue
            if skip_foliage and d[9]: continue
            if clip_mode == 0 and (d[7][3] < clip_min or d[7][2] > clip_max): continue
            d[1].render(moderngl.TRIANGLES, vertices=d[3], first=d[2], instances=d[4])
        ctx.finish()
        sh.use(location=1)
        shadow_state['key'] = key

    build_shadow_map(0, args.clip_y_min, args.clip_y_max)

    def draw_decals(skip_foliage=False, xz_bounds=None, clip_mode=1, clip_min=-999.0, clip_max=999.0):
        if not decal_draws:
            return
        prog['u_flip_v'].value = 1
        prog['u_is_water'].value = 0
        wmin_x = wmax_x = wmin_z = wmax_z = 0.0
        if xz_bounds is not None:
            wmin_x, wmax_x, wmin_z, wmax_z = xz_bounds

        def draw_one(d):
            prog['u_is_foliage'].value = d[9]
            prog['u_cutoff'].value = d[10]
            prog['u_color'].value = d[12]
            prog['u_uv_scale'].value = d[13]; prog['u_uv_off'].value = d[14]
            d[15].use(location=0); prog['u_has_tex'].value = d[16]
            prog['u_hide_up_faces'].value = 1 if id(d[0]) in fake_room_vaos else 0
            d[0].render(moderngl.TRIANGLES, vertices=d[3], first=d[2], instances=d[4])

        # Opaque / cutout decals and plastic sheets: full opacity, depth write on, slight bias.
        ctx.disable(moderngl.BLEND)
        ctx.depth_mask = True
        prog['u_depth_bias'].value = 2e-4
        prog['u_use_alpha'].value = 0
        for d in decal_draws:
            if d[17]: continue
            if skip_foliage and d[9]: continue
            if xz_bounds is not None:
                ab = d[7]
                if ab[1] < wmin_x or ab[0] > wmax_x or ab[5] < wmin_z or ab[4] > wmax_z: continue
            if clip_mode == 0 and (d[7][3] < clip_min or d[7][2] > clip_max): continue
            draw_one(d)

        # Genuine alpha-blended decals only.
        ctx.enable(moderngl.BLEND)
        ctx.blend_func = (moderngl.SRC_ALPHA, moderngl.ONE_MINUS_SRC_ALPHA)
        ctx.depth_mask = False
        prog['u_depth_bias'].value = 2e-4
        prog['u_use_alpha'].value = 1
        for d in decal_draws:
            if not d[17]: continue
            if skip_foliage and d[9]: continue
            if xz_bounds is not None:
                ab = d[7]
                if ab[1] < wmin_x or ab[0] > wmax_x or ab[5] < wmin_z or ab[4] > wmax_z: continue
            if clip_mode == 0 and (d[7][3] < clip_min or d[7][2] > clip_max): continue
            draw_one(d)
        prog['u_depth_bias'].value = 0.0
        prog['u_use_alpha'].value = 0
        ctx.depth_mask = True
        ctx.disable(moderngl.BLEND)

    wprog['u_terr_h'].value = 2
    wprog['u_terr_bounds'].value = (MIN_X, MAX_X, MIN_Z, MAX_Z)

    def draw_wall_cuts(vp_bytes, ppm, clip_mode, clip_min, clip_max, xz_bounds=None):
        if not wall_cut_draws:
            return
        span_y = float(clip_max) - float(clip_min)
        deep_mode = 1 if span_y > 8.0 else 0
        cut_y = float(clip_max) - min(0.68, 0.26 * max(span_y, 0.5))
        stroke_half = float(min(0.28, max(0.06, 1.5 / max(float(ppm), 1.0))))
        wprog['u_vp'].write(vp_bytes)
        wprog['u_clip_mode'].value = int(clip_mode)
        wprog['u_cut_y'].value = cut_y
        wprog['u_y_lo'].value = float(clip_min)
        wprog['u_y_hi'].value = float(clip_max)
        wprog['u_deep_mode'].value = deep_mode
        wprog['u_stroke_half'].value = stroke_half
        terr_h_tex.use(location=2)
        ctx.disable(moderngl.BLEND)
        ctx.depth_mask = True
        wmin_x = wmax_x = wmin_z = wmax_z = 0.0
        if xz_bounds is not None:
            wmin_x, wmax_x, wmin_z, wmax_z = xz_bounds
        for wv, first, count, inst, ab in wall_cut_draws:
            if xz_bounds is not None:
                if ab[1] < wmin_x or ab[0] > wmax_x or ab[5] < wmin_z or ab[4] > wmax_z: continue
            if clip_mode == 0 and (ab[3] < clip_min or ab[2] > clip_max): continue
            wv.render(moderngl.TRIANGLES, vertices=count, first=first, instances=inst)

    prog['u_light_vp'].write(light_vp.T.tobytes()); prog['u_sun_dir'].value = tuple(sun_dir.tolist())
    prog['u_tex'].value = 0; prog['u_shadow'].value = 1; prog['u_terr_h'].value = 2
    prog['u_terr_bounds'].value = (MIN_X, MAX_X, MIN_Z, MAX_Z)
    prog['u_has_terrain'].value = 1 if has_terrain else 0
    # Compute coastal vs inland water clip bounds from actual terrain edge elevations vs water Y.
    water_clip = (MIN_X - 500.0, MAX_X + 500.0, MIN_Z - 500.0, MAX_Z + 500.0)
    if has_terrain:
        water_ys = [d[7][2] for d in draws if d[8]]
        if water_ys:
            sea_y = float(np.median(water_ys))
            # Check 25th-percentile height along each of the 4 edges of the terrain bounding box
            xs_g = np.linspace(MIN_X, MAX_X, terr_h_grid.shape[1])
            zs_g = np.linspace(MIN_Z, MAX_Z, terr_h_grid.shape[0])
            ix0 = int(np.searchsorted(xs_g, t_min_x)); ix1 = max(ix0 + 1, int(np.searchsorted(xs_g, t_max_x)))
            iz0 = int(np.searchsorted(zs_g, t_min_z)); iz1 = max(iz0 + 1, int(np.searchsorted(zs_g, t_max_z)))
            ix0 = max(0, min(ix0, terr_h_grid.shape[1] - 2)); ix1 = max(ix0 + 1, min(ix1, terr_h_grid.shape[1] - 1))
            iz0 = max(0, min(iz0, terr_h_grid.shape[0] - 2)); iz1 = max(iz0 + 1, min(iz1, terr_h_grid.shape[0] - 1))
            band = 6
            h_min_x = float(np.percentile(terr_h_grid[iz0:iz1, ix0:min(ix1, ix0 + band)], 25))
            h_max_x = float(np.percentile(terr_h_grid[iz0:iz1, max(ix0, ix1 - band):ix1], 25))
            h_min_z = float(np.percentile(terr_h_grid[iz0:min(iz1, iz0 + band), ix0:ix1], 25))
            h_max_z = float(np.percentile(terr_h_grid[max(iz0, iz1 - band):iz1, ix0:ix1], 25))
            wc_min_x = (MIN_X - 500.0) if h_min_x <= sea_y + 2.0 else t_min_x
            wc_max_x = (MAX_X + 500.0) if h_max_x <= sea_y + 2.0 else t_max_x
            wc_min_z = (MIN_Z - 500.0) if h_min_z <= sea_y + 2.0 else t_min_z
            wc_max_z = (MAX_Z + 500.0) if h_max_z <= sea_y + 2.0 else t_max_z
            water_clip = (wc_min_x, wc_max_x, wc_min_z, wc_max_z)
            print(f"Coastal water clip (sea_y={sea_y:.1f}): {tuple(round(v, 1) for v in water_clip)}", flush=True)
    prog['u_water_clip'].value = water_clip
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
        return np.where(valid, ao, 1.0), medium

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
                for d in draws:
                    ab = d[7]
                    if ab[1] < tmin_x or ab[0] > tmax_x or ab[5] < tmin_z or ab[4] > tmax_z: continue
                    if clip_mode == 0 and (ab[3] < clip_min or ab[2] > clip_max): continue
                    if skip_foliage and d[9]: continue
                    if transparent_bg and d[8]: continue
                    prog['u_is_water'].value = d[8]
                    prog['u_is_foliage'].value = d[9]
                    prog['u_cutoff'].value = d[10]
                    prog['u_color'].value = d[11]; prog['u_uv_scale'].value = d[13]; prog['u_uv_off'].value = d[14]
                    d[15].use(location=0); prog['u_has_tex'].value = d[16]
                    prog['u_hide_up_faces'].value = 1 if id(d[0]) in fake_room_vaos else 0
                    d[0].render(moderngl.TRIANGLES, vertices=d[3], first=d[2], instances=d[4])
                draw_decals(skip_foliage, (tmin_x, tmax_x, tmin_z, tmax_z), clip_mode, clip_min, clip_max)
                if interior_mode == 1:
                    draw_wall_cuts(build_ortho_vp(tmin_x, tmax_x, tmin_z, tmax_z, Y_MIN, Y_MAX).T.tobytes(), R / (MAX_X - MIN_X), clip_mode, clip_min, clip_max, (tmin_x, tmax_x, tmin_z, tmax_z))
                resolve_target(draw_fbo, fbo)
                full_rgba[ty*T:(ty+1)*T, tx*T:(tx+1)*T] = np.frombuffer(ctex.read(), dtype=np.uint8).reshape(T,T,4)[::-1,:,:]
                full_dep[ty*T:(ty+1)*T, tx*T:(tx+1)*T] = np.frombuffer(dtex.read(), dtype=np.float32).reshape(T,T)[::-1,:]

        valid = full_dep < 0.9999
        wy_map = Y_MAX - full_dep * (Y_MAX - Y_MIN)
        ppm_pass = R / (MAX_X - MIN_X)
        ao, medium = height_ao(wy_map, valid, ppm_pass, interior_mode)
        rgb_f = np.clip(full_rgba[:,:,:3].astype(np.float32) * ao[:,:,None], 0.0, 255.0)
        wall_near = None
        if interior_mode == 1:
            wr = max(1, min(4, int(round(ppm_pass * 0.08))))
            wall_raw = np.where(valid, wy_map - medium, -99.0).astype(np.float32)
            max_wall = maximum_filter(wall_raw, size=2 * wr + 1)
            wall_self = np.clip((wall_raw - 1.05) / 0.50, 0.0, 1.0)
            wall_near = np.clip((max_wall - 1.15) / 0.50, 0.0, 1.0)
            wall_s = np.maximum(wall_self * 0.84, wall_near * 0.72)
            wall_col = np.array([14.0, 16.0, 20.0], dtype=np.float32)
            rgb_f = rgb_f * (1.0 - wall_s[:, :, None]) + wall_col[None, None, :] * wall_s[:, :, None]
        rgb = np.clip(rgb_f, 0, 255).astype(np.uint8)
        if transparent_bg:
            vis = valid if wall_near is None else (valid | (wall_near > 0.5))
            alpha = np.where(vis, 255, 0).astype(np.uint8)
            return np.dstack([rgb, alpha])
        return rgb

    rw_stats = {'blocks': 0, 'draw_s': 0.0, 'ao_read_s': 0.0, 'batches_drawn': 0, 'batches_total': 0}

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
        tw_draw0 = time.perf_counter()
        prog['u_flip_v'].value = 1
        drawn_batches = 0
        for d in draws:
            ab = d[7]
            if ab[1] < t_min_x or ab[0] > t_max_x or ab[5] < t_min_z or ab[4] > t_max_z: continue
            if clip_mode == 0 and (ab[3] < clip_min or ab[2] > clip_max): continue
            if skip_foliage and d[9]: continue
            if transparent_bg and d[8]: continue
            prog['u_is_water'].value = d[8]
            prog['u_is_foliage'].value = d[9]
            prog['u_cutoff'].value = d[10]
            prog['u_color'].value = d[11]; prog['u_uv_scale'].value = d[13]; prog['u_uv_off'].value = d[14]
            d[15].use(location=0); prog['u_has_tex'].value = d[16]
            prog['u_hide_up_faces'].value = 1 if id(d[0]) in fake_room_vaos else 0
            d[0].render(moderngl.TRIANGLES, vertices=d[3], first=d[2], instances=d[4])
            drawn_batches += 1
        draw_decals(skip_foliage, (t_min_x, t_max_x, t_min_z, t_max_z), clip_mode, clip_min, clip_max)
        if interior_mode == 1:
            draw_wall_cuts(build_ortho_vp(t_min_x, t_max_x, t_min_z, t_max_z, Y_MIN, Y_MAX).T.tobytes(), level_px / span_x, clip_mode, clip_min, clip_max, (t_min_x, t_max_x, t_min_z, t_max_z))
        resolve_target(draw_fbo, fbo)
        tw_draw1 = time.perf_counter()
        ppm = level_px / span_x
        oy, ox = py0 - hy0, px0 - hx0
        if not args.cpu_ao:
            result = gpu_height_ao_crop(ctex, dtex, fw, fh, ox, oy, w, h, ppm, interior_mode, transparent_bg)
            tw_ao1 = time.perf_counter()
        else:
            rgba = np.frombuffer(ctex.read(), dtype=np.uint8).reshape(fh, fw, 4)[::-1, :, :].copy()
            dep = np.frombuffer(dtex.read(), dtype=np.float32).reshape(fh, fw)[::-1, :].copy()
            valid = dep < 0.9999
            wy_map = Y_MAX - dep * (Y_MAX - Y_MIN)
            ao, medium = height_ao(wy_map, valid, ppm, interior_mode)
            rgb_f = np.clip(rgba[:, :, :3].astype(np.float32) * ao[:, :, None], 0.0, 255.0)
            wall_near = None
            if interior_mode == 1:
                wr = max(1, min(4, int(round(ppm * 0.08))))
                wall_raw = np.where(valid, wy_map - medium, -99.0).astype(np.float32)
                max_wall = maximum_filter(wall_raw, size=2 * wr + 1)
                wall_self = np.clip((wall_raw - 1.05) / 0.50, 0.0, 1.0)
                wall_near = np.clip((max_wall - 1.15) / 0.50, 0.0, 1.0)
                wall_s = np.maximum(wall_self * 0.84, wall_near * 0.72)
                wall_col = np.array([14.0, 16.0, 20.0], dtype=np.float32)
                rgb_f = rgb_f * (1.0 - wall_s[:, :, None]) + wall_col[None, None, :] * wall_s[:, :, None]
            rgb = np.clip(rgb_f, 0, 255).astype(np.uint8)
            if transparent_bg:
                vis = valid if wall_near is None else (valid | (wall_near > 0.5))
                alpha = np.where(vis, 255, 0).astype(np.uint8)
            else:
                alpha = np.full(valid.shape, 255, dtype=np.uint8)
            out = np.dstack([rgb, alpha])
            result = out[oy:oy + h, ox:ox + w]
            tw_ao1 = time.perf_counter()
        rw_stats['blocks'] += 1
        rw_stats['draw_s'] += (tw_draw1 - tw_draw0)
        rw_stats['ao_read_s'] += (tw_ao1 - tw_draw1)
        rw_stats['batches_drawn'] += drawn_batches
        rw_stats['batches_total'] += len(draws)
        return result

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
        resume_enabled = (not args.no_resume) and (region is None) and (args.profile_blocks <= 0)
        print(f"Tile pyramid: tile {tile_size}px, overview {ov}px, levels {sizes} "
              f"(finest {sizes[-1] / span:.2f} px/m)" + (f", region {region}" if region else "")
              + (" [GPU AO]" if not args.cpu_ao else " [CPU AO]"), flush=True)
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
        if args.layers in ('auto', 'reuse') and os.path.exists(lj):
            for e in json.load(open(lj)).get('layers', []):
                if e.get('id') == 'surface':
                    continue
                cmode = 1 if e.get('mode') == 'terrain_rel' else 0
                specs.append((e['id'], cmode, float(e.get('clip_y_min', -999)), float(e.get('clip_y_max', 999)), True,
                              e.get('pixel_rect', [0, 0, R, R]), e.get('file')))
        want = None if not args.tile_layers else {s.strip() for s in args.tile_layers.split(',') if s.strip()}
        active_specs = [sp for sp in specs if want is None or sp[0] in want]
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

        resume_key = make_resume_key(map_name, tile_size, args.detail_ppm, surf_ppm, sizes, surf_levels, bounds)
        resume_state = load_resume_state(args.out, resume_key) if resume_enabled else None
        prejournal_ok = False
        if resume_enabled and resume_state is None:
            prejournal_ok = can_resume_prejournal(args.out, args.prefix, R, map_name, bounds)
            resume_state = dict(resume_key, layers={})
            if prejournal_ok:
                print("Resume: found compatible partial output folder (pre-journal); skipping completed blocks.", flush=True)
        elif resume_state is not None:
            print("Resume: loaded .tiles_resume.json; skipping completed blocks/levels.", flush=True)

        def save_resume():
            if resume_enabled and resume_state is not None:
                save_json_atomic(resume_state, os.path.join(args.out, RESUME_FILE), indent=1)

        def layer_sizes(lid):
            return sizes[:surf_levels] if lid == 'surface' else sizes

        def layer_tile_total(lid):
            total = 0
            for _level, L in enumerate(layer_sizes(lid)):
                rng_ = region_tile_range(region, L, tile_size, bounds)
                if rng_ is not None:
                    total += (rng_[1] - rng_[0] + 1) * (rng_[3] - rng_[2] + 1)
            return total

        map_tile_total = sum(layer_tile_total(sp[0]) for sp in active_specs)
        map_tile_done = 0
        work_done = 0       # non-skipped tiles processed in this run (for accurate ETA)
        work_skipped = 0
        work_t0 = time.time()
        last_progress_t = 0.0

        def report_tiles(layer_label, level_tag, layer_done, layer_total, force=False):
            nonlocal last_progress_t
            now = time.time()
            if not force and (now - last_progress_t) < 0.4:
                return
            last_progress_t = now
            elapsed = max(0.1, now - work_t0)
            rem = max(0, map_tile_total - map_tile_done)
            rate_note = ""
            if work_done >= 8 and elapsed >= 0.5:
                rate = work_done / elapsed
                eta_str = format_eta(rem / max(rate, 1e-3))
                rate_note = f" ({rate:.1f} tiles/s, ~{eta_str} left)"
            emit_progress('tiles', map_tile_done, map_tile_total,
                          f"{layer_label} {level_tag}: {layer_done} / {layer_total} tiles{rate_note}")

        # Helper to check if a later layer already has tiles on disk (for pre-journal partial resume).
        def any_later_layer_has_tiles(spec_idx):
            for j in range(spec_idx + 1, len(active_specs)):
                jlid = active_specs[j][0]
                jfinest = len(layer_sizes(jlid)) - 1
                jdir = os.path.join(args.out, 'tiles', jlid, f'z{jfinest}')
                if os.path.isdir(jdir) and any(f.endswith(('.jpg', '.png')) for f in os.listdir(jdir)):
                    return True
            return False

        layers_doc = {}
        profile_limit = int(args.profile_blocks or 0)
        profile_hit = False
        downsample_s_total = 0.0
        encode_wait_s_total = 0.0
        max_workers = min(12, os.cpu_count() or 8)

        for spec_idx, (lid, cmode, cmin, cmax, transparent, prect, lfile) in enumerate(active_specs):
            if profile_hit:
                break
            lsizes = layer_sizes(lid)
            finest_idx = len(lsizes) - 1
            layer_total = layer_tile_total(lid)
            layer_done = 0
            layer_label = 'surface' if lid == 'surface' else lid.replace('_', ' ')
            report_tiles(layer_label, f"z{finest_idx}", 0, layer_total, force=True)

            ext = tile_ext(transparent)
            entry = {'transparent': transparent, 'ext': ext, 'pixel_rect': prect, 'levels': []}
            occ_mask = None
            if transparent:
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
                    save_image_file(lim, fo_path)
                    entry['overview'] = fo_rel
                occ_mask = floor_alpha_masks.get(lid)
                if occ_mask is None and 'overview' in entry:
                    occ_mask = load_occupancy_mask_from_overview(os.path.join(args.out, entry['overview']), prect, R)

            layer_rstate = None
            if resume_enabled and resume_state is not None:
                layer_rstate = resume_state['layers'].setdefault(lid, {'finest_blocks': [], 'done_levels': []})

            def load_prev_outside_region(level, L, rng):
                w_set, j_set = set(), set()
                if region is not None and old is not None:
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
                                    w_set.add(t)
                                    if transparent and keep_ext == 'jpg':
                                        j_set.add(t)
                    except Exception:
                        pass
                return w_set, j_set

            def cleanup_level_dir(level, written, jpg_written):
                level_dir = os.path.join(args.out, 'tiles', lid, f'z{level}')
                if os.path.isdir(level_dir):
                    for name in os.listdir(level_dir):
                        if '.tmp.' in name:
                            remove_file(os.path.join(level_dir, name))
                            continue
                        stem, suffix = os.path.splitext(name)
                        parts = stem.split('_')
                        if suffix in ('.png', '.jpg') and len(parts) == 2 and all(part.isdigit() for part in parts):
                            if stem in written:
                                want_suffix = '.jpg' if (not transparent or stem in jpg_written) else '.png'
                                if suffix != want_suffix:
                                    remove_file(os.path.join(level_dir, name))
                            elif region is None:
                                remove_file(os.path.join(level_dir, name))

            # ---- Step A: Render FINEST level on GPU (with resume + thread-pool encoding) ----
            level_results = {}  # level -> (lvl_doc, written, jpg_written)
            L = lsizes[finest_idx]
            tl = time.time()
            n = tile_grid(L, tile_size)
            rng = region_tile_range(region, L, tile_size, bounds)
            written, jpg_written = load_prev_outside_region(finest_idx, L, rng)
            count = 0
            resumed_tiles = 0
            culled = 0
            occ_skipped = 0

            if rng is not None:
                ppm = L / span
                halo = int(math.ceil(4.0 * max(1.5, ppm * 1.5))) + 2
                c0, c1, r0, r1 = rng
                block_tiles = max(1, (4096 - 2 * min(halo, 512)) // tile_size)

                # Build block list and filter culled/empty-mask tiles upfront.
                blocks = []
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
                                    p_old = os.path.join(args.out, tile_rel_path(lid, finest_idx, col, row, ext))
                                    remove_tile_files(p_old)
                                    tid = f'{col}_{row}'
                                    written.discard(tid)
                                    jpg_written.discard(tid)
                                    layer_done += 1
                                    map_tile_done += 1
                                    work_skipped += 1
                                    continue
                                keep.append((col, row))
                        if keep:
                            blocks.append((c_block, r_block, keep))

                done_blocks = set()
                if layer_rstate is not None:
                    if layer_rstate.get('finest_blocks'):
                        done_blocks = {(int(b[0]), int(b[1])) for b in layer_rstate['finest_blocks']}
                    elif prejournal_ok:
                        done_blocks = find_prejournal_done_blocks(
                            args.out, lid, finest_idx, blocks, block_tiles, transparent,
                            any_later_layer_has_tiles(spec_idx))
                        if done_blocks:
                            layer_rstate['finest_blocks'] = [[cb, rb] for cb, rb in sorted(done_blocks)]
                            save_resume()

                pool = ThreadPoolExecutor(max_workers=max_workers)
                futures = []
                blocks_since_save = 0

                def drain(limit):
                    nonlocal futures, encode_wait_s_total
                    if len(futures) <= limit:
                        return
                    tw = time.perf_counter()
                    while len(futures) > limit:
                        done, pending = wait(futures, return_when=FIRST_COMPLETED)
                        for f in done:
                            f.result()
                        futures = list(pending)
                    encode_wait_s_total += (time.perf_counter() - tw)

                try:
                    for c_block, r_block, keep in blocks:
                        if (c_block, r_block) in done_blocks:
                            for col, row in keep:
                                found = find_existing_tile(args.out, lid, finest_idx, col, row, transparent)
                                tid = f'{col}_{row}'
                                if found is not None:
                                    fext, _ = found
                                    written.add(tid)
                                    if transparent and fext == 'jpg':
                                        jpg_written.add(tid)
                                    else:
                                        jpg_written.discard(tid)
                                    resumed_tiles += 1
                                layer_done += 1
                                map_tile_done += 1
                                work_skipped += 1
                            report_tiles(layer_label, f"z{finest_idx}", layer_done, layer_total)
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
                                p_old = os.path.join(args.out, tile_rel_path(lid, finest_idx, col, row, ext))
                                remove_tile_files(p_old)
                                written.discard(tid)
                                jpg_written.discard(tid)
                                layer_done += 1
                                map_tile_done += 1
                                work_done += 1
                                continue
                            t_ext = tile_save_ext(t, transparent)
                            rel = tile_rel_path(lid, finest_idx, col, row, t_ext)
                            p = os.path.join(args.out, rel)
                            os.makedirs(os.path.dirname(p), exist_ok=True)
                            futures.append(pool.submit(save_tile_image, t, p, t_ext == 'png'))
                            written.add(tid)
                            if transparent and t_ext == 'jpg':
                                jpg_written.add(tid)
                            else:
                                jpg_written.discard(tid)
                            count += 1
                            layer_done += 1
                            map_tile_done += 1
                            work_done += 1
                            drain(96)

                        if layer_rstate is not None:
                            done_blocks.add((c_block, r_block))
                            layer_rstate['finest_blocks'].append([c_block, r_block])
                            blocks_since_save += 1
                            if blocks_since_save >= 16:
                                drain(0)
                                save_resume()
                                blocks_since_save = 0

                        report_tiles(layer_label, f"z{finest_idx}", layer_done, layer_total)
                        if profile_limit > 0 and rw_stats['blocks'] >= profile_limit:
                            profile_hit = True
                            break
                    drain(0)
                finally:
                    pool.shutdown(wait=True)

            if profile_hit:
                break

            cleanup_level_dir(finest_idx, written, jpg_written)
            if layer_rstate is not None:
                if finest_idx not in layer_rstate['done_levels']:
                    layer_rstate['done_levels'].append(finest_idx)
                save_resume()

            lvl_doc = {
                'level': finest_idx, 'size': L, 'cols': n, 'rows': n,
                'pixels_per_meter': round(L / span, 4),
                'tiles': sorted(written, key=lambda s: tuple(int(v) for v in s.split('_'))),
            }
            if transparent and jpg_written:
                lvl_doc['jpg_tiles'] = sorted(jpg_written, key=lambda s: tuple(int(v) for v in s.split('_')))
            level_results[finest_idx] = (lvl_doc, written, jpg_written)
            culled_total += culled
            notes = []
            if resumed_tiles:
                notes.append(f"{resumed_tiles} resumed")
            if cull is not None:
                notes.append(f"{culled} outside border")
            if occ_skipped:
                notes.append(f"{occ_skipped} empty by mask")
            if transparent and jpg_written:
                notes.append(f"{len(jpg_written)} opaque JPG")
            skip_note = f" ({', '.join(notes)})" if notes else ""
            print(f"  {lid} z{finest_idx} ({L}px, {L / span:.2f} px/m): {count} tiles written, {len(written)} listed{skip_note}, {time.time() - tl:.1f}s", flush=True)

            # ---- Step B: Build COARSER levels (finest-1 down to 0) by 2x2 downsampling ----
            # For surface layers with border culling, render a coarse full-map outer pass (<= 9000 px, ~3-6 px/m)
            # for tiles outside/straddling the playable border so coasts and outer terrain stay visible without
            # chunky black border cutouts, at minimal extra disk/time cost.
            outer_level = None
            if not transparent and cull is not None and finest_idx > 0 and region is None:
                cands = [lv for lv in range(finest_idx) if lsizes[lv] <= 9000]
                outer_level = max(cands) if cands else 0
            incomplete = None
            if outer_level is not None:
                incomplete = incomplete_surface_coverage(lsizes, tile_size, outer_level, finest_idx, level_results)
                if layer_rstate is not None and not layer_rstate.get('outer_fill_v2'):
                    # Rebuild coarse levels left by an interrupted render from the previous generator.
                    layer_rstate['done_levels'] = [lv for lv in layer_rstate.get('done_levels', []) if lv > outer_level]
                    layer_rstate['outer_fill_v2'] = True
                    save_resume()
            for level in range(finest_idx - 1, -1, -1):
                tl_c = time.time()
                L_c = lsizes[level]
                L_child = lsizes[level + 1]
                n_c = tile_grid(L_c, tile_size)
                rng_c = region_tile_range(region, L_c, tile_size, bounds)
                w_c, j_c = load_prev_outside_region(level, L_c, rng_c)
                _, child_w, child_j = level_results[level + 1]
                c_written_now = 0
                c_resumed = 0

                if rng_c is not None:
                    c0, c1, r0, r1 = rng_c
                    level_already_done = (layer_rstate is not None and level in layer_rstate.get('done_levels', []))
                    if level_already_done:
                        for row in range(r0, r1 + 1):
                            for col in range(c0, c1 + 1):
                                found = find_existing_tile(args.out, lid, level, col, row, transparent)
                                tid = f'{col}_{row}'
                                if found is not None:
                                    fext, _ = found
                                    w_c.add(tid)
                                    if transparent and fext == 'jpg':
                                        j_c.add(tid)
                                    c_resumed += 1
                                layer_done += 1
                                map_tile_done += 1
                                work_skipped += 1
                        report_tiles(layer_label, f"z{level}", layer_done, layer_total)
                    else:
                        level_dir = os.path.join(args.out, 'tiles', lid, f'z{level}')
                        os.makedirs(level_dir, exist_ok=True)
                        # Only submit parent tiles that have at least one child tile present,
                        # except at outer_level where missing/partial outer surface tiles are rendered directly at coarse px/m.
                        tasks = []
                        outer_render = []
                        for row in range(r0, r1 + 1):
                            for col in range(c0, c1 + 1):
                                c_cnt = sum(
                                    1 for dc in (0, 1) for dr in (0, 1)
                                    if f'{col * 2 + dc}_{row * 2 + dr}' in child_w
                                )
                                if level == outer_level and (c_cnt < 4 or f'{col}_{row}' in incomplete[level]):
                                    outer_render.append((col, row))
                                elif c_cnt == 0:
                                    p_old = os.path.join(args.out, tile_rel_path(lid, level, col, row, ext))
                                    remove_tile_files(p_old)
                                    layer_done += 1
                                    map_tile_done += 1
                                    work_done += 1
                                else:
                                    tasks.append((col, row))

                        if outer_render:
                            ppm_c = L_c / span
                            halo_c = int(math.ceil(4.0 * max(1.5, ppm_c * 1.5))) + 2
                            bt_c = max(1, (4096 - 2 * min(halo_c, 512)) // tile_size)
                            outer_set = set(outer_render)
                            oblocks = []
                            for rb in range(r0, r1 + 1, bt_c):
                                for cb in range(c0, c1 + 1, bt_c):
                                    kp = [(c, r) for r in range(rb, min(r1, rb + bt_c - 1) + 1)
                                          for c in range(cb, min(c1, cb + bt_c - 1) + 1) if (c, r) in outer_set]
                                    if kp:
                                        oblocks.append(kp)
                            with ThreadPoolExecutor(max_workers=max_workers) as opool:
                                ofuts = []
                                for kp in oblocks:
                                    rects = [(c, r) + tuple(tile_pixel_rect(c, r, L_c, tile_size)) for c, r in kp]
                                    bx0 = min(rc[2] for rc in rects); by0 = min(rc[3] for rc in rects)
                                    bx1 = max(rc[2] + rc[4] for rc in rects); by1 = max(rc[3] + rc[5] for rc in rects)
                                    bimg = render_window(L_c, bx0, by0, bx1 - bx0, by1 - by0, cmode, cmin, cmax,
                                                         interior_mode=1 if surface_is_ground else 0,
                                                         skip_terrain=False, skip_foliage=False,
                                                         transparent_bg=False, halo=halo_c)
                                    for c, r, x0, y0, w, h in rects:
                                        t = bimg[y0 - by0:y0 - by0 + h, x0 - bx0:x0 - bx0 + w].copy()
                                        tid = f'{c}_{r}'
                                        if tile_is_empty(t, False):
                                            p_old = os.path.join(args.out, tile_rel_path(lid, level, c, r, ext))
                                            remove_tile_files(p_old)
                                        else:
                                            t_ext = tile_save_ext(t, False)
                                            p = os.path.join(args.out, tile_rel_path(lid, level, c, r, t_ext))
                                            os.makedirs(os.path.dirname(p), exist_ok=True)
                                            ofuts.append(opool.submit(save_tile_image, t, p, t_ext == 'png'))
                                            w_c.add(tid)
                                            c_written_now += 1
                                        layer_done += 1
                                        map_tile_done += 1
                                        work_done += 1
                                for f in ofuts:
                                    f.result()
                            print(f"    {lid} z{level} outer fill ({L_c}px, {ppm_c:.2f} px/m): {len(outer_render)} coarse outer tiles rendered", flush=True)

                        def do_downsample_one(col, row):
                            arr = downsample_tile_quad(
                                args.out, lid, level + 1, L_child, L_c, col, row, tile_size,
                                transparent, child_w, child_j
                            )
                            tid = f'{col}_{row}'
                            if arr is None:
                                p_old = os.path.join(args.out, tile_rel_path(lid, level, col, row, ext))
                                remove_tile_files(p_old)
                                return (tid, None)
                            t_ext = tile_save_ext(arr, transparent)
                            p = os.path.join(args.out, tile_rel_path(lid, level, col, row, t_ext))
                            save_tile_image(arr, p, t_ext == 'png')
                            return (tid, t_ext)

                        with ThreadPoolExecutor(max_workers=max_workers) as dpool:
                            pending = []
                            for col, row in tasks:
                                pending.append(dpool.submit(do_downsample_one, col, row))
                                if len(pending) >= 128:
                                    done, still = wait(pending, return_when=FIRST_COMPLETED)
                                    for f in done:
                                        tid, t_ext = f.result()
                                        if t_ext is not None:
                                            w_c.add(tid)
                                            if transparent and t_ext == 'jpg':
                                                j_c.add(tid)
                                            c_written_now += 1
                                        layer_done += 1
                                        map_tile_done += 1
                                        work_done += 1
                                    pending = list(still)
                                    report_tiles(layer_label, f"z{level}", layer_done, layer_total)
                            for f in pending:
                                tid, t_ext = f.result()
                                if t_ext is not None:
                                    w_c.add(tid)
                                    if transparent and t_ext == 'jpg':
                                        j_c.add(tid)
                                    c_written_now += 1
                                layer_done += 1
                                map_tile_done += 1
                                work_done += 1
                        report_tiles(layer_label, f"z{level}", layer_done, layer_total)

                cleanup_level_dir(level, w_c, j_c)
                if layer_rstate is not None:
                    if level not in layer_rstate['done_levels']:
                        layer_rstate['done_levels'].append(level)
                    save_resume()

                lvl_doc_c = {
                    'level': level, 'size': L_c, 'cols': n_c, 'rows': n_c,
                    'pixels_per_meter': round(L_c / span, 4),
                    'tiles': sorted(w_c, key=lambda s: tuple(int(v) for v in s.split('_'))),
                }
                if transparent and j_c:
                    lvl_doc_c['jpg_tiles'] = sorted(j_c, key=lambda s: tuple(int(v) for v in s.split('_')))
                level_results[level] = (lvl_doc_c, w_c, j_c)
                dt_c = time.time() - tl_c
                downsample_s_total += dt_c
                tag = f"{c_resumed} resumed" if c_resumed else f"{c_written_now} downsampled"
                print(f"  {lid} z{level} ({L_c}px, {L_c / span:.2f} px/m): {tag}, {len(w_c)} listed, {dt_c:.1f}s", flush=True)

            if outer_level is not None:
                actual_incomplete = incomplete_surface_coverage(lsizes, tile_size, outer_level, finest_idx, level_results)
                filled = fill_intermediate_outer_tiles(
                    args.out, lid, lsizes, tile_size, outer_level, finest_idx, level_results, actual_incomplete,
                    overview_path=os.path.join(args.out, ov_file), max_workers=max_workers)
                if filled:
                    print(f"    {lid}: filled outer terrain into {filled} intermediate tiles", flush=True)
                entry['outer_level'] = outer_level
                entry['outer_fill_complete'] = True

            # Store levels coarsest-to-finest (z0..zN) in manifest
            for level in range(len(lsizes)):
                entry['levels'].append(level_results[level][0])

            report_tiles(layer_label, "done", layer_total, layer_total, force=True)
            if lid == 'surface':
                stale = remove_deeper_level_dirs(args.out, 'surface', len(entry['levels']))
                if stale:
                    print(f"  surface: removed stale deeper zoom folders {', '.join(stale)}", flush=True)
            layers_doc[lid] = entry

        if rw_stats['blocks'] > 0:
            avg_cull = 100.0 * (1.0 - rw_stats['batches_drawn'] / max(1, rw_stats['batches_total']))
            print(f"Render stats: {rw_stats['blocks']} GPU blocks | draw={rw_stats['draw_s']:.2f}s "
                  f"| ao+read={rw_stats['ao_read_s']:.2f}s | encode_wait={encode_wait_s_total:.2f}s "
                  f"| downsample={downsample_s_total:.2f}s | frustum_culled={avg_cull:.1f}%", flush=True)
        if profile_hit:
            print(f"Profile stop reached after {rw_stats['blocks']} blocks ({time.time() - tt0:.2f}s).", flush=True)
            return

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
        save_json_atomic(doc, manifest_path, indent=1)
        remove_file(alternate_image_path(ov_path))
        if resume_enabled:
            remove_file(os.path.join(args.out, RESUME_FILE))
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
        resume_can_reuse_base = (
            not args.no_resume
            and not args.tile_region
            and not args.test_bbox
            and args.profile_blocks <= 0
            and os.path.exists(ov_path)
            and is_valid_tile_file(ov_path)
            and os.path.exists(os.path.join(args.out, f'{args.prefix}_layers.json'))
            and (os.path.exists(os.path.join(args.out, RESUME_FILE)) or can_resume_prejournal(args.out, args.prefix, R, scene.get('map', args.prefix.replace('_topdown', '')), (MIN_X, MAX_X, MIN_Z, MAX_Z)))
        )
        if (args.tiles_only or args.skip_surface or resume_can_reuse_base) and os.path.exists(ov_path):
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
    save_json_atomic(reg, os.path.join(args.out, f'{args.prefix}_{R}_registration.json'), indent=2)

    # 2. Automatic Interior / Floor / Underground layers
    if (args.tiles_only or (tiled_output and resume_can_reuse_base)) and os.path.exists(os.path.join(args.out, f'{args.prefix}_layers.json')):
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
        if not uses_absolute_floor_layers(scene.get('map', ''), has_terrain):
            # Terrain-relative layers work cleanly across hillsides & valleys
            layer_specs = [
                ('underground', 'Underground', 1, -45.0, -0.75, -45.0, -1.2),
                ('floor_1', 'Interior Floor 1', 1, 0.05, 2.65, -0.8, 2.7),
                ('floor_2', 'Interior Floor 2', 1, 2.85, 5.85, 2.7, 5.9),
                ('floor_3', 'Interior Floor 3', 1, 6.05, 9.25, 5.9, 9.5),
            ]
        else:
            # Indoor / multi-story maps (Factory, Labs, Labyrinth), outdoor no-terrain maps (Ground Zero),
            # and flat multi-level outdoor maps over carved terrain (Interchange).
            map_name_str = scene.get('map', '')
            map_key = ''.join(ch for ch in str(map_name_str or '').strip().lower() if ch.isalnum())
            explicit = OUTDOOR_EXPLICIT_FLOORS.get(map_key)
            if explicit:
                for lid, lname, ylo, yhi, pymin, pymax in explicit:
                    layer_specs.append((lid, lname, 0, ylo, yhi, pymin, pymax))
                print(f"Using {len(layer_specs)} explicit floor Y-slices for {map_name_str}", flush=True)
            else:
                floors = indoor_floors if indoor_floors is not None else detect_indoor_floors(xforms, mesh_ids, meshes_meta, map_name_str)
                py_ranges = make_contiguous_floor_ranges(floors)
                print(f"Detected {len(floors)} indoor floor Y-slices: {floors} (player ranges: {py_ranges})", flush=True)
                has_outdoor_underground = canonical_indoor_map(map_name_str) is None and len(floors) >= 2
                for idx, ((ylo, yhi), (pymin, pymax)) in enumerate(zip(floors, py_ranges)):
                    if has_outdoor_underground and idx == 0:
                        layer_specs.append(('underground', f'Underground (Y {ylo:.1f}..{yhi:.1f}m)', 0, ylo, yhi, pymin, pymax))
                    else:
                        fnum = idx if has_outdoor_underground else idx + 1
                        layer_specs.append((f'floor_{fnum}', f'Floor {fnum} (Y {ylo:.1f}..{yhi:.1f}m)', 0, ylo, yhi, pymin, pymax))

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
        save_json_atomic(layers_doc, layers_json_path, indent=2)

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
        release_ao_cache()
        release_cached_target()
        ctx.release()

if __name__ == '__main__':
    main()
