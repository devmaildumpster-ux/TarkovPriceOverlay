"""Local Windows/Linux EFT map extractor — reads EscapeFromTarkov_Data directly from your EFT install.
No staging, no .resS packing required on a full install, never reads game memory (run while EFT is closed).
Clean-room implementation for TarkovPriceOverlay; Unity scene/LOD/MicroSplat concepts
informed by the open-source atlas project (MIT); coordinate/map conventions informed by
TarkovLootDesk (reused with permission).
"""
import os, sys, json, time, math, re, argparse, collections
try:
    import ctypes
    ctypes.CDLL('ucrtbase')._setmaxstdio(8192)
except Exception:
    pass

PROGRESS_PREFIX = '@@PROGRESS'


def emit_progress(phase, done, total, detail=''):
    """Machine-readable progress line for the in-app generator (ignored by humans reading the log)."""
    detail = str(detail).replace('|', '/').replace('\n', ' ')
    print(f"{PROGRESS_PREFIX}|{phase}|{int(done)}|{int(total)}|{detail}", flush=True)

import numpy as np
from PIL import Image
import UnityPy

try:
    import texture2ddecoder
except ImportError:
    texture2ddecoder = None

SKIP_NAME_SUBS = (
    'collider', 'ballistic', 'trigger', 'occluder', 'occlusion', 'fogvolume',
    'reflectionprobe', 'lightprobe', 'shadowcaster', 'shadow_only', '_shadow',
    'shadow_', 'navmesh', 'skybox', 'portal_', 'culling', 'invisible',
    'wire_tamozhnya', 'wiregenerator', 'custom_multiscene_wire', 'custom_wire_',
    # Textured signs, posters, papers and floor decals (lab_papper_decal*, lab_decal_plane, *_decal) are kept;
    # only shadow-blob decals, puddles and splat masks stay excluded.
    'decal_shdw', 'carshadow', 'splat_', 'puddle', 'impostor', 'billboard',
    '_background', 'background_', 'terrain_base', 'granit_ograda', 'sandbox', '_bg_',
    'corpse_', 'zombie_', 'dead_body', 'bevel_decal',
)
def skip_name_subs_for_map(map_id):
    """Per-map SKIP_NAME_SUBS. 'sandbox' excludes the distant Ground Zero backdrop on Streets, not Ground Zero itself."""
    m = ''.join(ch for ch in str(map_id or '').strip().lower() if ch.isalnum())
    if m in ('groundzero', 'groundzero21', 'groundzerotutorial', 'sandbox', 'sandboxhigh'):
        return tuple(sub for sub in SKIP_NAME_SUBS if sub != 'sandbox')
    return SKIP_NAME_SUBS

TREE_SKIP_EXACT = {'cylinder', 'cube', 'capsule', 'sphere', 'shadow', 'collider'}

FMT_DTYPE = {
    0: (np.float32, 4), 1: (np.float16, 2), 2: (np.uint8, 1), 3: (np.int8, 1),
    4: (np.uint16, 2), 5: (np.int16, 2), 6: (np.uint8, 1), 7: (np.int8, 1),
    8: (np.uint16, 2), 9: (np.int16, 2), 10: (np.uint32, 4), 11: (np.int32, 4),
}
ALBEDO_PRIORITY = [
    '_MainTex', '_BaseMap', '_Albedo', '_BaseColorMap', '_Diffuse',
    '_BaseAlbedoASmoothness', '_MainTex0', '_Tex0', '_TopAlbedoASmoothness',
]
FOLIAGE_RE = re.compile(
    r'(^|[^a-z])(leaf|leaves|foliage|branch|branches|bush|pine|birch|spruce|fir|grass|fern|needle|filbert|chamaenerion|plant_|tree_|_tree)',
    re.I,
)
BARK_RE = re.compile(r'(bark|trunk|stump|log_|wood_)', re.I)
DECAL_MAT_RE = re.compile(
    r'(decal|puddle|footprint|blood|dirt_blend|road_blend|mud_blend|terrain_blend|gravel_blend|splat_mask|stain|deferred|shadow)',
    re.I,
)
NORMAL_TEX_SUBS = ('_normal', '_nrm', '_bump', 'normal_', '_nm', 'billboards_normal')

MAP_SCENE_FILTERS = {
    'woods': ('Locations/Woods/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night')),
    'customs': ('Locations/Custom/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background')),
    'shoreline': ('Locations/shorline/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background')),
    'interchange': ('Locations/Shopping_Mall/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background')),
    'reserve': ('Locations/Reserve_Base/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background')),
    'lighthouse': ('Locations/Lighthouse/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background')),
    'streets': ('Locations/City/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background')),
    'groundzero': ('Locations/Sandbox/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background')),
    'ground_zero': ('Locations/Sandbox/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background')),
    'factory': ('Locations/Factory_Rework/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background')),
    'labs': ('Locations/Laboratory/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background')),
    'endoftheline': ('Locations/End_of_line/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background')),
    'end_of_the_line': ('Locations/End_of_line/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background')),
    'icebreaker': ('Locations/Icebreaker/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background', '_cutscene')),
    'labyrinth': ('Locations/Labyrinth/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background', '_quests')),
    'the_labyrinth': ('Locations/Labyrinth/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background', '_quests')),
    'the-labyrinth': ('Locations/Labyrinth/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background', '_quests')),
    # Terminal: 'Terminal_Area_01_CutScene*' scenes are real Area 01 geometry, so only 'cutscene_content' is excluded.
    'terminal': ('Locations/Terminal/', ('_ai', '_scripts', '_culling', '_sound', '_loot', '_night', '_background', 'cutscene_content', '_quests', '_levelborders')),
}


def discover_levels(eft_data, map_id):
    ggm = UnityPy.load(os.path.join(eft_data, 'globalgamemanagers'))
    prefix, excludes = MAP_SCENE_FILTERS.get(map_id.lower(), (f'Locations/{map_id}/', ('_ai', '_scripts', '_culling')))
    pl = prefix.lower()
    levels = []
    for o in ggm.objects:
        if o.type.name == 'BuildSettings':
            for idx, s in enumerate(o.read_typetree().get('scenes', [])):
                sl = s.lower()
                if pl in sl and not any(ex in sl for ex in excludes):
                    if os.path.exists(os.path.join(eft_data, f'level{idx}')):
                        levels.append(f'level{idx}')
            break
    return levels


def quat_to_mat(q):
    x, y, z, w = q['x'], q['y'], q['z'], q['w']
    n = math.sqrt(x*x + y*y + z*z + w*w) or 1.0
    x, y, z, w = x/n, y/n, z/n, w/n
    return np.array([
        [1-2*(y*y+z*z), 2*(x*y-z*w),   2*(x*z+y*w)],
        [2*(x*y+z*w),   1-2*(x*x+z*z), 2*(y*z-x*w)],
        [2*(x*z-y*w),   2*(y*z+x*w),   1-2*(x*x+y*y)],
    ], dtype=np.float32)


def trs_mat(tt):
    p = tt['m_LocalPosition']; r = tt['m_LocalRotation']; s = tt['m_LocalScale']
    M = np.eye(4, dtype=np.float32)
    M[:3, :3] = quat_to_mat(r) * np.array([s['x'], s['y'], s['z']], dtype=np.float32)[None, :]
    M[:3, 3] = [p['x'], p['y'], p['z']]
    return M


def bilinear_wrap(arr, fy, fx):
    h, w = arr.shape[:2]
    py = (fy * h) % h; px = (fx * w) % w
    y0 = np.floor(py).astype(np.int32); x0 = np.floor(px).astype(np.int32)
    y1 = (y0 + 1) % h; x1 = (x0 + 1) % w
    wy = (py - y0)[:, None, None]; wx = (px - x0)[None, :, None]
    c00 = arr[y0[:, None], x0[None, :]]; c01 = arr[y0[:, None], x1[None, :]]
    c10 = arr[y1[:, None], x0[None, :]]; c11 = arr[y1[:, None], x1[None, :]]
    return (c00 * (1 - wx) + c01 * wx) * (1 - wy) + (c10 * (1 - wx) + c11 * wx) * wy


def load_ress_packs(specs):
    """Optional packed .resS fallback for headless environments without full .resS files."""
    index = {}
    tex_mips = {}
    fps = []
    for spec in specs or []:
        man_path, bin_path = spec.split(':', 1)
        fp = open(bin_path, 'rb')
        fps.append(fp)
        with open(man_path, 'r') as f:
            man = json.load(f)
        if 'ranges' in man:
            cur = 0
            for r in man['ranges']:
                if isinstance(r, dict):
                    key = (r['resS'], int(r['off']), int(r['sz']))
                    poff = int(r.get('pack_offset', cur))
                    psz = int(r['sz'])
                else:
                    key = (r[0], int(r[1]), int(r[2]))
                    poff = cur
                    psz = int(r[2])
                index[key] = (fp, poff, psz)
                cur += psz
            for k, v in man.get('textures', {}).items():
                tex_mips[k] = v
        else:
            for k, v in man.items():
                parts = k.rsplit(':', 2)
                if len(parts) == 3:
                    index[(parts[0], int(parts[1]), int(parts[2]))] = (fp, int(v[0]), int(v[1]))
    return index, tex_mips, fps


def decode_bc_image(raw, w, h, fmt):
    if texture2ddecoder is None or not raw:
        return None
    try:
        if fmt == 10:
            dec = texture2ddecoder.decode_bc1(raw, w, h)
            arr = np.frombuffer(dec, dtype=np.uint8).reshape(h, w, 4)[:, :, [2, 1, 0, 3]]
            return Image.fromarray(arr, 'RGBA').transpose(Image.FLIP_TOP_BOTTOM)
        elif fmt == 12:
            dec = texture2ddecoder.decode_bc3(raw, w, h)
            arr = np.frombuffer(dec, dtype=np.uint8).reshape(h, w, 4)[:, :, [2, 1, 0, 3]]
            return Image.fromarray(arr, 'RGBA').transpose(Image.FLIP_TOP_BOTTOM)
        elif fmt == 25:
            dec = texture2ddecoder.decode_bc7(raw, w, h)
            arr = np.frombuffer(dec, dtype=np.uint8).reshape(h, w, 4)[:, :, [2, 1, 0, 3]]
            return Image.fromarray(arr, 'RGBA').transpose(Image.FLIP_TOP_BOTTOM)
        elif fmt == 4 and len(raw) >= w * h * 4:
            return Image.fromarray(np.frombuffer(raw[:w*h*4], dtype=np.uint8).reshape(h, w, 4), 'RGBA').transpose(Image.FLIP_TOP_BOTTOM)
        elif fmt == 3 and len(raw) >= w * h * 3:
            return Image.fromarray(np.frombuffer(raw[:w*h*3], dtype=np.uint8).reshape(h, w, 3), 'RGB').convert('RGBA').transpose(Image.FLIP_TOP_BOTTOM)
    except Exception:
        return None
    return None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--eft-data', required=True, help='Path to EscapeFromTarkov_Data')
    ap.add_argument('--map', default='woods', help='Map id (e.g. woods)')
    ap.add_argument('--out', required=True, help='Cache output directory')
    ap.add_argument('--tex-max', type=int, default=2048, help='Max albedo texture dimension (512 default on GPU)')
    ap.add_argument('--terrain-res', type=int, default=4096, help='Baked terrain splat resolution per slice')
    ap.add_argument('--ress-pack', action='append', default=[], help='Optional manifest.json:pack.bin fallback for missing .resS files')
    ap.add_argument('--season', choices=['summer', 'winter'], default='summer', help='Foliage season look (summer de-snows _winter foliage atlases to match summer MicroSplat terrain)')
    args = ap.parse_args()

    t0 = time.time()
    D = args.eft_data
    OUT = args.out
    os.makedirs(os.path.join(OUT, 'meshes'), exist_ok=True)
    os.makedirs(os.path.join(OUT, 'tex'), exist_ok=True)

    pack_index, pack_tex_mips, _pack_fps = load_ress_packs(args.ress_pack)

    skip_name_subs = skip_name_subs_for_map(args.map)
    levels = discover_levels(D, args.map)
    if not levels:
        raise RuntimeError(f"No BuildSettings scenes found for map '{args.map}' in {D}")
    print(f"Discovered {len(levels)} scenes for {args.map}: {levels}", flush=True)
    emit_progress('extract', 0, len(levels), f"discovered {len(levels)} scenes")

    envs = {}
    disk_fps = collections.OrderedDict()
    # One shared UnityPy environment for every scene/asset file. Each separate UnityPy.load() opens the
    # file's external dependencies again and never closes them; maps whose scenes reference many
    # sharedassets files (Ground Zero) then exceed the ~8192 open-file limit while saving textures
    # ("OSError: [Errno 24] Too many open files"). Sharing the environment loads each dependency once.
    shared_env = UnityPy.Environment()
    shared_env.path = D
    # Even inside one environment, UnityPy re-opens a dependency file every time another file lists it as an
    # external (SerializedFile.load_dependencies calls load_file without checking), leaking the previous handle.
    # Return the already loaded file instead, so each game file is opened at most once.
    _unity_load_file = shared_env.load_file

    def _load_file_once(file, *a, **kw):
        if isinstance(file, str):
            existing = shared_env.get_cab(file)
            if existing is not None:
                return existing
        return _unity_load_file(file, *a, **kw)

    shared_env.load_file = _load_file_once

    def file_objects(sf):
        """Objects that belong to this serialized file only (a shared environment also holds other files)."""
        objs = getattr(sf, 'objects', {})
        return list(objs.values()) if isinstance(objs, dict) else list(objs)

    def get_env(fname):
        if fname not in envs:
            p = os.path.join(D, fname)
            if not os.path.exists(p):
                envs[fname] = None
                return None
            sf = shared_env.load_file(p)
            if hasattr(sf, 'files') and not hasattr(sf, 'externals'):
                sf = list(sf.files.values())[0]
            exts = [fname] + [os.path.basename(e.path) for e in sf.externals]
            by_pid = {o.path_id: o for o in file_objects(sf)}
            envs[fname] = (sf, exts, by_pid)
        return envs[fname]

    def read_ress(resS_name, offset, size):
        p = os.path.join(D, resS_name)
        if os.path.exists(p):
            if resS_name in disk_fps:
                disk_fps.move_to_end(resS_name)
            else:
                if len(disk_fps) >= 48:
                    _, old_fp = disk_fps.popitem(last=False)
                    try: old_fp.close()
                    except Exception: pass
                disk_fps[resS_name] = open(p, 'rb')
            fp = disk_fps[resS_name]
            fp.seek(offset)
            data = fp.read(size)
            if len(data) == size:
                return data
            return None
        entry = pack_index.get((resS_name, offset, size))
        if entry is not None:
            fp, poff, psz = entry
            fp.seek(poff)
            data = fp.read(psz)
            if len(data) == psz:
                return data
        return None

    def resolve_pptr(exts, pptr):
        if not pptr:
            return None
        pid = pptr.get('m_PathID', 0)
        fid = pptr.get('m_FileID', 0)
        if not pid or fid < 0 or fid >= len(exts):
            return None
        return (exts[fid], pid)

    def decode_channel(raw, vc, soff, stride, coff, cfmt, cdim):
        if cdim == 0 or stride == 0 or vc == 0 or cfmt not in FMT_DTYPE:
            return None
        dt, bpe = FMT_DTYPE[cfmt]
        if soff + vc * stride > len(raw) or coff + cdim * bpe > stride:
            return None
        buf = np.frombuffer(raw, dtype=np.uint8, count=vc * stride, offset=soff).reshape(vc, stride)
        arr = np.ascontiguousarray(buf[:, coff:coff + cdim * bpe]).view(dt).reshape(vc, cdim).astype(np.float32)
        if cfmt == 2:
            arr /= 255.0
        elif cfmt == 3:
            arr /= 127.0
        elif cfmt == 4:
            arr /= 65535.0
        elif cfmt == 5:
            arr /= 32767.0
        return arr

    mesh_stats = {'ok': 0, 'rejected_aabb': 0, 'rejected_stream': 0, 'skipped_name': 0}

    def decode_mesh(fname, pid):
        res = get_env(fname)
        if not res:
            return None
        o = res[2].get(pid)
        if not o:
            return None
        tt = o.read_typetree()
        mname = tt.get('m_Name', f'm_{pid}') or f'm_{pid}'
        if any(s in mname.lower() for s in skip_name_subs):
            mesh_stats['skipped_name'] += 1
            return None
        vd = tt.get('m_VertexData', {})
        vc = int(vd.get('m_VertexCount', 0))
        chs = vd.get('m_Channels', [])
        if vc <= 0 or not chs:
            return None
        sd = tt.get('m_StreamData', {})
        if int(sd.get('size', 0)) > 0:
            raw = read_ress(os.path.basename(sd['path']), int(sd['offset']), int(sd['size']))
            if raw is None or len(raw) != int(sd['size']):
                mesh_stats['rejected_stream'] += 1
                return None
        else:
            raw = vd.get('m_DataSize', b'')
            if isinstance(raw, list):
                raw = bytes(raw)
            if not raw:
                return None

        # Unity 2022 channel layout: low nibble = component dimension, high bits = format/compression flags
        ss = {}
        for ch in chs:
            dim = int(ch.get('dimension', 0)) & 0xF
            if dim == 0:
                continue
            st = int(ch['stream'])
            fmt = int(ch['format'])
            bpe = FMT_DTYPE.get(fmt, (np.float32, 4))[1]
            ss[st] = max(ss.get(st, 0), int(ch['offset']) + dim * bpe)
        if not ss:
            return None
        so = {}
        cur = 0
        for st in sorted(ss.keys()):
            so[st] = cur
            cur += vc * ss[st]
            cur = (cur + 15) & ~15
        if cur > len(raw) and len(ss) == 1:
            st0 = next(iter(ss))
            if len(raw) % vc == 0:
                ss[st0] = len(raw) // vc
                so[st0] = 0
            else:
                mesh_stats['rejected_stream'] += 1
                return None

        def gch(idx):
            if idx >= len(chs):
                return None
            ch = chs[idx]
            dim = int(ch.get('dimension', 0)) & 0xF
            if dim == 0:
                return None
            st = int(ch['stream'])
            if st not in so:
                return None
            return decode_channel(raw, vc, so[st], ss[st], int(ch['offset']), int(ch['format']), dim)

        pos = gch(0)
        if pos is None or pos.shape[1] < 3:
            mesh_stats['rejected_stream'] += 1
            return None
        pos = pos[:, :3]
        if not np.all(np.isfinite(pos)):
            mesh_stats['rejected_stream'] += 1
            return None

        bmin = pos.min(axis=0)
        bmax = pos.max(axis=0)
        actual_max = float((bmax - bmin).max())
        if actual_max > 2500.0 or float(np.abs(pos).max()) > 10000.0:
            mesh_stats['rejected_aabb'] += 1
            return None

        # Validate decoded vertex bounds against Unity's serialized m_LocalAABB (drop garbage streams)
        aabb = tt.get('m_LocalAABB', {})
        ac = aabb.get('m_Center', {})
        ae = aabb.get('m_Extent', {})
        raw_sms = tt.get('m_SubMeshes', [])
        if ae:
            exp_min = np.array([float(ac.get('x', 0)) - float(ae.get('x', 0)),
                                float(ac.get('y', 0)) - float(ae.get('y', 0)),
                                float(ac.get('z', 0)) - float(ae.get('z', 0))], dtype=np.float32)
            exp_max = np.array([float(ac.get('x', 0)) + float(ae.get('x', 0)),
                                float(ac.get('y', 0)) + float(ae.get('y', 0)),
                                float(ac.get('z', 0)) + float(ae.get('z', 0))], dtype=np.float32)
            exp_span = float((exp_max - exp_min).max())
            aabb_err = float(max(np.abs(bmin - exp_min).max(), np.abs(bmax - exp_max).max()))
            # Single-submesh meshes must closely match m_LocalAABB; multi-submesh combined meshes can span further
            tol = max(exp_span * 1.5, 4.0) if len(raw_sms) <= 1 else max(exp_span * 6.0, 12.0)
            if exp_span > 0.001 and aabb_err > tol:
                mesh_stats['rejected_aabb'] += 1
                return None

        nrm = gch(1)
        nrm = (nrm[:, :3] if (nrm is not None and nrm.shape[1] >= 3 and np.all(np.isfinite(nrm[:, :3])))
               else np.tile(np.array([0, 1, 0], dtype=np.float32), (vc, 1)))
        uv = gch(4)
        uv = (uv[:, :2] if (uv is not None and uv.shape[1] >= 2 and np.all(np.isfinite(uv[:, :2])))
              else np.zeros((vc, 2), dtype=np.float32))

        ib = tt.get('m_IndexBuffer', b'')
        if isinstance(ib, list):
            ib = bytes(ib)
        if not ib:
            return None
        ifmt = int(tt.get('m_IndexFormat', 0))
        indices = np.frombuffer(ib, dtype=(np.uint32 if ifmt == 1 else np.uint16)).astype(np.uint32).copy()
        bpe_i = 4 if ifmt == 1 else 2
        sms = []
        for sm in raw_sms:
            if int(sm.get('topology', 0)) != 0:
                continue
            ic = int(sm['indexCount'])
            fi = int(sm['firstByte']) // bpe_i
            bv = int(sm.get('baseVertex', 0))
            if ic < 3 or fi + ic > len(indices):
                continue
            if bv != 0:
                indices[fi:fi + ic] += bv
            if int(indices[fi:fi + ic].max()) >= vc:
                continue
            sms.append((fi, ic))
        if not sms:
            return None
        mesh_stats['ok'] += 1
        return {
            'name': mname, 'pos': pos, 'nrm': nrm, 'uv': uv,
            'indices': indices, 'submeshes': sms,
            'bmin': bmin.tolist(), 'bmax': bmax.tolist(),
        }

    tex_cache = {}

    def decode_texture(fname, pid, max_dim=None):
        max_dim = max_dim or args.tex_max
        key = f"{fname}:{pid}"
        if key in tex_cache:
            return tex_cache[key]
        res = get_env(fname)
        if not res or pid not in res[2]:
            tex_cache[key] = (None, [0.45, 0.45, 0.43, 1.0], 1.0, 1.0)
            return tex_cache[key]
        tt = res[2][pid].read_typetree()
        tname = tt.get('m_Name', '')
        if any(k in tname.lower() for k in NORMAL_TEX_SUBS):
            tex_cache[key] = (None, [0.45, 0.45, 0.43, 1.0], 1.0, 1.0)
            return tex_cache[key]
        safe = f"{fname.replace('.', '_')}_{abs(pid)}.png"
        out_p = os.path.join(OUT, 'tex', safe)
        if not os.path.exists(out_p):
            im = None
            # 1) Prefer UnityPy direct decode when .resS is on disk (standard on Windows PC)
            sd = tt.get('m_StreamData', {})
            sd_path = os.path.basename(sd.get('path', '')) if sd else ''
            sd_sz = int(sd.get('size', 0)) if sd else 0
            if sd_sz == 0 or os.path.exists(os.path.join(D, sd_path)):
                try:
                    im = res[2][pid].read().image
                    if im is not None:
                        im = im.convert('RGBA')
                except Exception:
                    im = None
            # 2) Fallback to packed .resS ranges (headless box without full .resS files)
            if im is None and key in pack_tex_mips:
                info = pack_tex_mips[key]
                raw = read_ress(info['resS'], int(info['off']), int(info['sz']))
                im = decode_bc_image(raw, int(info['w']), int(info['h']), int(info['fmt']))
            if im is None and sd_sz > 0:
                raw = read_ress(sd_path, int(sd['offset']), sd_sz)
                im = decode_bc_image(raw, int(tt.get('m_Width', 0)), int(tt.get('m_Height', 0)), int(tt.get('m_TextureFormat', 0)))
            if im is None:
                tex_cache[key] = (None, [0.45, 0.45, 0.43, 1.0], 1.0, 1.0)
                return tex_cache[key]
            if args.season == 'summer' and 'winter' in tname.lower() and not any(b in tname.lower() for b in ('bark', 'trunk', 'wood')):
                a = np.asarray(im, dtype=np.float32) / 255.0
                rgb = a[:, :, :3]
                mx = rgb.max(axis=2); mn = rgb.min(axis=2)
                sat = (mx - mn) / np.maximum(mx, 1e-4)
                lum = 0.299 * rgb[:, :, 0] + 0.587 * rgb[:, :, 1] + 0.114 * rgb[:, :, 2]
                # Smoothly remap low-saturation snow/frost pixels to natural dark conifer/birch green
                snow_w = np.clip((lum - 0.22) / 0.35, 0.0, 1.0) * np.clip((0.32 - sat) / 0.22, 0.0, 1.0)
                tl = tname.lower()
                if any(k in tl for k in ('plant_wolf', 'filbert', 'brush', 'fern')):
                    tgt = np.array([0.38, 0.17, 0.05], dtype=np.float32)  # autumn russet bushes
                    shade = np.clip(0.50 + 0.65 * lum, 0.35, 1.15)[:, :, None]
                elif any(k in tl for k in ('birch', 'tree01', 'tree02', 'tree03')):
                    tgt = np.array([0.30, 0.20, 0.06], dtype=np.float32)  # warm autumn birch/deciduous
                    shade = np.clip(0.48 + 0.62 * lum, 0.35, 1.10)[:, :, None]
                else:
                    tgt = np.array([0.055, 0.095, 0.038], dtype=np.float32)  # deep dark conifer pine
                    shade = np.clip(0.42 + 0.58 * lum, 0.30, 0.95)[:, :, None]
                rgb_new = rgb * (1.0 - snow_w[:, :, None]) + (tgt[None, None, :] * shade) * snow_w[:, :, None]
                a[:, :, :3] = np.clip(rgb_new, 0.0, 1.0)
                im = Image.fromarray((a * 255.0).astype(np.uint8), 'RGBA')
            if max(im.width, im.height) > max_dim:
                im.thumbnail((max_dim, max_dim), Image.Resampling.LANCZOS)
            im.save(out_p)
        with Image.open(out_p) as opened:
            arr = np.asarray(opened.convert('RGBA'), dtype=np.float32) / 255.0
        avg = arr.reshape(-1, 4).mean(axis=0).tolist()
        if avg[0] > 0.85 and 0.42 < avg[1] < 0.58 and 0.42 < avg[2] < 0.58:
            tex_cache[key] = (None, [0.45, 0.45, 0.43, 1.0], 1.0, 1.0)
            return tex_cache[key]
        tex_cache[key] = (safe, avg, float(arr[:, :, 3].min()), float(arr[:, :, 3].max()))
        return tex_cache[key]

    mat_cache = {}

    def extract_material(fname, pid):
        key = f"{fname}:{pid}"
        if key in mat_cache:
            return mat_cache[key]
        res = get_env(fname)
        if not res or pid not in res[2]:
            mat_cache[key] = None
            return None
        _, exts, by_pid = res
        tt = by_pid[pid].read_typetree()
        mname = tt.get('m_Name', '')
        sp = tt.get('m_SavedProperties', {})
        # Resolve shader name if available
        sh_name = ''
        sref = resolve_pptr(exts, tt.get('m_Shader'))
        if sref and get_env(sref[0]) and sref[1] in get_env(sref[0])[2]:
            try:
                stt = get_env(sref[0])[2][sref[1]].read_typetree()
                sh_name = (stt.get('m_ParsedForm', {}).get('m_Name') or stt.get('m_Name') or '').lower()
            except Exception:
                sh_name = ''
        color = [1.0, 1.0, 1.0, 1.0]
        for kv in sp.get('m_Colors', []):
            k, v = (kv[0], kv[1]) if isinstance(kv, (list, tuple)) else (kv['first'], kv['second'])
            if k in ('_Color', '_BaseColor', '_TintColor'):
                color = [float(v.get('r', 1)), float(v.get('g', 1)), float(v.get('b', 1)), float(v.get('a', 1))]
                break
        cutoff = 0.0
        mode = 0
        for kv in sp.get('m_Floats', []):
            k, v = (kv[0], kv[1]) if isinstance(kv, (list, tuple)) else (kv['first'], kv['second'])
            if k == '_Cutoff':
                cutoff = float(v)
            elif k == '_Mode':
                mode = int(round(float(v)))
        kws = ' '.join(
            tt.get('m_ShaderKeywords', []) if isinstance(tt.get('m_ShaderKeywords'), list) else [str(tt.get('m_ShaderKeywords', ''))]
        ).lower()
        ml = mname.lower()
        is_water = ('water' in ml or 'lake' in ml or 'river' in ml or 'water' in sh_name)
        is_decal = (
            bool(DECAL_MAT_RE.search(ml))
            or ('decal' in sh_name and not is_water)
            or sh_name.startswith('hidden/')
            or 'particles/' in sh_name
        )
        is_foliage = bool(FOLIAGE_RE.search(ml)) and not bool(BARK_RE.search(ml))
        is_cutout = ('alphatest' in kws or mode == 1 or is_foliage)
        is_transparent = ('alphablend' in kws or 'alphapremultiply' in kws or mode in (2, 3))
        tex_envs = {
            (kv[0] if isinstance(kv, (list, tuple)) else kv['first']): (kv[1] if isinstance(kv, (list, tuple)) else kv['second'])
            for kv in sp.get('m_TexEnvs', [])
        }
        tex_png = None
        uv_scale = [1.0, 1.0]
        uv_off = [0.0, 0.0]
        avg = [0.45, 0.45, 0.43, 1.0]
        amin = 1.0
        amax = 1.0
        for pn in ALBEDO_PRIORITY:
            tv = tex_envs.get(pn)
            if not tv:
                continue
            tref = resolve_pptr(exts, tv.get('m_Texture'))
            if tref:
                tp, av, a0, a1 = decode_texture(tref[0], tref[1])
                if tp:
                    tex_png, avg, amin, amax = tp, av, a0, a1
                    sc = tv.get('m_Scale', {})
                    of = tv.get('m_Offset', {})
                    uv_scale = [float(sc.get('x', 1)), float(sc.get('y', 1))]
                    uv_off = [float(of.get('x', 0)), float(of.get('y', 0))]
                    break
        if is_cutout and (tex_png is None or amax < 0.85 or amin > 0.15):
            is_cutout = False
            cutoff = 0.0
        elif is_cutout:
            cutoff = min(max(cutoff, 0.15), 0.28) if is_foliage else min(max(cutoff, 0.25), 0.5)
        if is_foliage and tex_png is None:
            color = [0.10, 0.16, 0.07, 1.0]
            is_cutout = False
        elif tex_png is None and not is_water and (color[0] + color[1] + color[2]) > 2.55:
            if any(k in ml for k in ('log', 'wood', 'timber', 'plank', 'board', 'pallet', 'barn', 'hut', 'cabin', 'shed', 'crate', 'box', 'stump', 'bark')):
                color = [0.36, 0.28, 0.20, 1.0]
            elif any(k in ml for k in ('sandbag', 'bag', 'tent', 'canvas', 'tarp', 'cloth', 'fabric')):
                color = [0.35, 0.34, 0.27, 1.0]
            elif any(k in ml for k in ('roof', 'metal', 'iron', 'steel', 'corrug', 'fence', 'wall', 'concrete', 'rock', 'stone', 'cliff')):
                color = [0.36, 0.37, 0.38, 1.0]
            else:
                color = [0.40, 0.39, 0.37, 1.0]
        mat_cache[key] = {
            'name': mname, 'color': color, 'tex': tex_png, 'avg': avg,
            'uv_scale': uv_scale, 'uv_off': uv_off, 'cutout': is_cutout,
            'cutoff': cutoff, 'transparent': is_transparent, 'water': is_water,
            'foliage': is_foliage, 'decal': is_decal, 'shader': sh_name,
        }
        return mat_cache[key]

    # MicroSplat summer scales
    ms_uvscale, ms_pertex = 233.3333, [1.0] * 12
    res17 = get_env('sharedassets17.assets')
    if res17:
        for o in file_objects(res17[0]):
            if o.type.name == 'Material' and o.read_typetree().get('m_Name') == 'MicroSplat_HQ_summer':
                sp = o.read_typetree().get('m_SavedProperties', {})
                for kv in sp.get('m_Colors', []):
                    k, v = (kv[0], kv[1]) if isinstance(kv, (list, tuple)) else (kv['first'], kv['second'])
                    if k == '_UVScale':
                        ms_uvscale = float(v.get('r', 233.3333))
                for kv in sp.get('m_TexEnvs', []):
                    k, v = (kv[0], kv[1]) if isinstance(kv, (list, tuple)) else (kv['first'], kv['second'])
                    if k == '_PerTexProps':
                        pid = v.get('m_Texture', {}).get('m_PathID', 0)
                        if pid in res17[2]:
                            t = res17[2][pid].read()
                            raw = bytes(t.image_data)
                            W, H = int(t.m_Width), int(t.m_Height)
                            if int(t.m_TextureFormat) == 20 and len(raw) >= W * H * 16:
                                ms_pertex = np.frombuffer(raw[:W*H*16], dtype=np.float32).reshape(H, W, 4)[0, :12, 0].tolist()
                break

    terrains_out = []
    tree_instances_out = []
    tree_proto_cache = {}

    def resolve_tree_proto(pfn, ppid):
        k = (pfn, ppid)
        if k in tree_proto_cache:
            return tree_proto_cache[k]
        pres = get_env(pfn)
        if not pres or ppid not in pres[2] or pres[2][ppid].type.name != 'GameObject':
            tree_proto_cache[k] = []
            return []
        _, pexts, pby = pres
        gtt = pby[ppid].read_typetree()
        tf_pid = None
        lod0 = set()
        all_lod = set()
        for c in gtt.get('m_Component', []):
            cp = c.get('component', c) if isinstance(c, dict) else c[1]
            cr = resolve_pptr(pexts, cp)
            if cr and cr[0] == pfn and cr[1] in pby:
                co = pby[cr[1]]
                if co.type.name == 'Transform':
                    tf_pid = cr[1]
                elif co.type.name == 'LODGroup':
                    for li, lod in enumerate(co.read_typetree().get('m_LODs', [])):
                        for r in lod.get('renderers', []):
                            rid = r.get('renderer', {}).get('m_PathID', 0)
                            if rid:
                                all_lod.add(rid)
                                if li == 0:
                                    lod0.add(rid)
        parts = []
        stack = [(tf_pid, np.eye(4, dtype=np.float32))] if tf_pid else []
        vis = set()
        while stack:
            tp, pM = stack.pop()
            if not tp or tp in vis or tp not in pby:
                continue
            vis.add(tp)
            ttt = pby[tp].read_typetree()
            cM = pM @ trs_mat(ttt) if tp != tf_pid else np.eye(4, dtype=np.float32)
            for ch in ttt.get('m_Children', []):
                cr = resolve_pptr(pexts, ch)
                if cr and cr[0] == pfn:
                    stack.append((cr[1], cM))
            gp = ttt['m_GameObject']['m_PathID']
            if gp not in pby:
                continue
            cgtt = pby[gp].read_typetree()
            if not cgtt.get('m_IsActive', 1):
                continue
            cname_l = cgtt.get('m_Name', '').lower()
            # Skip untextured AI-occluder/collider primitives inside tree prefabs (Cylinder/Cube/Shadow)
            if cname_l in TREE_SKIP_EXACT or any(s in cname_l for s in ('collider', 'shadow', 'billboard', 'impostor')):
                continue
            mref = None
            matrefs = []
            mr_pid = 0
            for c in cgtt.get('m_Component', []):
                cp = c.get('component', c) if isinstance(c, dict) else c[1]
                cr = resolve_pptr(pexts, cp)
                if cr and cr[0] == pfn and cr[1] in pby:
                    co = pby[cr[1]]
                    if co.type.name == 'MeshFilter':
                        mref = resolve_pptr(pexts, co.read_typetree().get('m_Mesh'))
                    elif co.type.name == 'MeshRenderer':
                        mrtt = co.read_typetree()
                        if mrtt.get('m_Enabled', 1) and mrtt.get('m_CastShadows', 1) != 3:
                            mr_pid = cr[1]
                            matrefs = [m for m in (resolve_pptr(pexts, mp) for mp in mrtt.get('m_Materials', [])) if m]
            if not (mref and matrefs):
                continue
            if all_lod and mr_pid in all_lod and mr_pid not in lod0:
                continue
            if not all_lod and any(s in cname_l for s in ('lod1', 'lod2', 'lod3')):
                continue
            parts.append((mref, matrefs, cM))
        tree_proto_cache[k] = parts
        return parts

    def bake_terrain(tdref, pos):
        _, exts, by = get_env(tdref[0])
        tt = by[tdref[1]].read_typetree()
        tname = tt['m_Name']
        hm = tt['m_Heightmap']
        hres = int(hm['m_Resolution'])
        sx = (hres - 1) * float(hm['m_Scale']['x'])
        sz = (hres - 1) * float(hm['m_Scale']['z'])
        sy = float(hm['m_Scale']['y'])
        heights = np.array(hm['m_Heights'], dtype=np.float32).reshape(hres, hres) / 32766.0 * sy + pos[1]
        np.save(os.path.join(OUT, f'terrain_{tname}_h.npy'), heights)
        R = args.terrain_res
        sp = tt['m_SplatDatabase']
        # Resize each splat channel independently as 'L' (PIL RGBA.resize premultiplies RGB by A,
        # which zeros out ch[4..6] including Gravel_Road_B whenever ch[7]==0!)
        alphas = []
        for ap in sp.get('m_AlphaTextures', []):
            aim = get_env(resolve_pptr(exts, ap)[0])[2][resolve_pptr(exts, ap)[1]].read().image.convert('RGBA').transpose(Image.FLIP_TOP_BOTTOM)
            chs = [np.asarray(c.resize((R, R), Image.Resampling.BICUBIC), dtype=np.float32) / 255.0 for c in aim.split()]
            alphas.append(np.stack(chs, axis=-1))
        layer_imgs = {}
        for li, lp in enumerate(sp.get('m_TerrainLayers', [])):
            lr = resolve_pptr(exts, lp)
            if not lr:
                continue
            lres = get_env(lr[0])
            if not lres or lr[1] not in lres[2] or lres[2][lr[1]].type.name != 'TerrainLayer':
                continue
            dr = resolve_pptr(lres[1], lres[2][lr[1]].read_typetree().get('m_DiffuseTexture'))
            if dr:
                tp, _, _, _ = decode_texture(dr[0], dr[1], max_dim=1024)
                if tp:
                    with Image.open(os.path.join(OUT, 'tex', tp)) as opened:
                        layer_imgs[li] = np.asarray(opened.convert('RGB'), dtype=np.float32) / 255.0
        any_grass = layer_imgs.get(0) if 0 in layer_imgs else (layer_imgs.get(8) if 8 in layer_imgs else next(iter(layer_imgs.values()), None))
        any_ground = layer_imgs.get(1, layer_imgs.get(3, any_grass))
        any_gravel = layer_imgs.get(7, layer_imgs.get(2, any_ground))
        fb = {
            0: any_grass, 1: any_ground, 2: any_gravel, 3: layer_imgs.get(3, any_ground),
            4: any_gravel, 5: any_gravel, 6: layer_imgs.get(6, any_gravel), 7: any_gravel,
            8: layer_imgs.get(8, any_grass), 9: layer_imgs.get(6, any_gravel),
            10: any_gravel, 11: layer_imgs.get(8, any_grass),
        }
        accum = np.zeros((R, R, 3), dtype=np.float32)
        wsum = np.zeros((R, R), dtype=np.float32)
        u01 = np.arange(R, dtype=np.float32) / R
        for li in range(min(12, len(alphas) * 4)):
            w = alphas[li // 4][:, :, li % 4]
            if w.max() < 0.004:
                continue
            tim = layer_imgs.get(li, fb.get(li))
            if tim is None:
                continue
            rep = min(ms_uvscale * (ms_pertex[li] if li < len(ms_pertex) else 1.0), 220.0)
            accum += bilinear_wrap(tim, u01 * rep, u01 * rep) * w[:, :, None]
            wsum += w
        if any_grass is not None:
            rem = np.clip(1.0 - wsum, 0.0, 1.0)
            accum += bilinear_wrap(any_grass, u01 * 120.0, u01 * 120.0) * rem[:, :, None]
            wsum += rem
        m = wsum > 1e-4
        accum[m] /= wsum[m, None]
        alb_name = f'terrain_{tname}_albedo.png'
        Image.fromarray(np.clip(accum * 255, 0, 255).astype(np.uint8), 'RGB').save(os.path.join(OUT, alb_name))

        dd = tt.get('m_DetailDatabase', {})
        protos = []
        for pr in dd.get('m_TreePrototypes', []):
            pref = resolve_pptr(exts, pr.get('prefab'))
            protos.append(resolve_tree_proto(*pref) if pref else [])
        n_trees = 0
        for ti in dd.get('m_TreeInstances', []):
            pi = int(ti.get('index', -1))
            if 0 <= pi < len(protos) and protos[pi]:
                tp = ti['position']
                wx = pos[0] + float(tp['x']) * sx
                wz = pos[2] + float(tp['z']) * sz
                wy = float(heights[
                    min(hres - 1, max(0, int(round(float(tp['z']) * (hres - 1))))),
                    min(hres - 1, max(0, int(round(float(tp['x']) * (hres - 1))))),
                ])
                ws, hs, rot = float(ti.get('widthScale', 1)), float(ti.get('heightScale', 1)), float(ti.get('rotation', 0))
                c, s = math.cos(rot), math.sin(rot)
                T = np.array([[c * ws, 0, s * ws, wx], [0, hs, 0, wy], [-s * ws, 0, c * ws, wz], [0, 0, 0, 1]], dtype=np.float32)
                for mref, matrefs, lM in protos[pi]:
                    tree_instances_out.append((mref, matrefs, T @ lM, None))
                n_trees += 1
        print(f"  Baked terrain {tname} ({R}x{R}), {sum(1 for p in protos if p)}/{len(protos)} tree protos -> {n_trees} trees", flush=True)
        return {'name': tname, 'pos': pos, 'size': [sx, sy, sz], 'res': hres, 'height_npy': f'terrain_{tname}_h.npy', 'albedo_png': alb_name}

    instances = []
    used_meshes = set()
    used_mats = set()
    for lvl_index, lvl in enumerate(levels):
        emit_progress('extract', lvl_index, len(levels), f"scene {lvl_index + 1}/{len(levels)}: {lvl}")
        res = get_env(lvl)
        if not res:
            continue
        env, exts, _ = res
        tfs = {}; go2tf = {}; gos = {}; mfs = {}; all_lod = set(); lod0 = set()
        for o in file_objects(env):
            tn = o.type.name
            if tn == 'Transform':
                tt = o.read_typetree()
                tfs[o.path_id] = tt
                if tt['m_GameObject']['m_PathID']:
                    go2tf[tt['m_GameObject']['m_PathID']] = o.path_id
            elif tn == 'GameObject':
                tt = o.read_typetree()
                gos[o.path_id] = (tt.get('m_Name', ''), bool(tt.get('m_IsActive', 1)))
            elif tn == 'MeshFilter':
                tt = o.read_typetree()
                mr = resolve_pptr(exts, tt.get('m_Mesh'))
                if tt['m_GameObject']['m_PathID'] and mr:
                    mfs[tt['m_GameObject']['m_PathID']] = mr
            elif tn == 'LODGroup':
                for li, lod in enumerate(o.read_typetree().get('m_LODs', [])):
                    for r in lod.get('renderers', []):
                        rid = r.get('renderer', {}).get('m_PathID', 0)
                        if rid:
                            all_lod.add(rid)
                            if li == 0:
                                lod0.add(rid)
        ac = {}; wc = {}

        def active_h(gp):
            if gp in ac:
                return ac[gp]
            ch = []; cur = gp; ans = True
            for _ in range(256):
                if not cur:
                    break
                if cur in ac:
                    ans = ac[cur]
                    break
                gi = gos.get(cur)
                if not gi or not gi[1]:
                    ans = False
                    break
                ch.append(cur)
                tp = go2tf.get(cur)
                if not tp:
                    break
                ft = tfs[tp]['m_Father']['m_PathID']
                if not ft or ft not in tfs:
                    break
                cur = tfs[ft]['m_GameObject']['m_PathID']
            for x in ch:
                ac[x] = ans
            return ans

        def world_m(tp):
            if tp in wc:
                return wc[tp]
            ch = []; cur = tp
            for _ in range(256):
                if not cur or cur not in tfs or cur in wc:
                    break
                ch.append(cur)
                cur = tfs[cur]['m_Father']['m_PathID']
            W = wc[cur] if (cur and cur in wc) else np.eye(4, dtype=np.float32)
            for p in reversed(ch):
                W = W @ trs_mat(tfs[p])
                wc[p] = W
            return W

        for o in file_objects(env):
            tn = o.type.name
            if tn == 'MeshRenderer':
                tt = o.read_typetree()
                if not tt.get('m_Enabled', 1) or tt.get('m_CastShadows', 1) == 3:
                    continue
                if o.path_id in all_lod and o.path_id not in lod0:
                    continue
                gp = tt['m_GameObject']['m_PathID']
                if not active_h(gp) or gp not in mfs:
                    continue
                if any(s in gos.get(gp, ('', True))[0].lower() for s in skip_name_subs):
                    continue
                tp = go2tf.get(gp)
                if not tp:
                    continue
                sbi = tt.get('m_StaticBatchInfo', {})
                sb_range = None
                if sbi and int(sbi.get('subMeshCount', 0)) > 0:
                    sb_range = (int(sbi.get('firstSubMesh', 0)), int(sbi.get('subMeshCount', 0)))
                    sbr = tt.get('m_StaticBatchRoot', {}).get('m_PathID', 0)
                    W = world_m(sbr) if sbr and sbr in tfs else np.eye(4, dtype=np.float32)
                else:
                    W = world_m(tp)
                if not np.all(np.isfinite(W[:3, 3])) or abs(W[0, 3]) > 2500 or abs(W[2, 3]) > 2500:
                    continue
                mrs = [m for m in (resolve_pptr(exts, mp) for mp in tt.get('m_Materials', [])) if m]
                if not mrs:
                    gn_l = gos.get(gp, ('', True))[0].lower()
                    if 'water' in gn_l and not any(x in gn_l for x in ('cooler', 'bottle', 'puddle', 'collider', 'ballistic', 'shadow')):
                        mrs = [('__builtin__', -999)]
                    else:
                        continue
                instances.append((mfs[gp], mrs, W, sb_range))
                used_meshes.add(mfs[gp])
                for m in mrs:
                    used_mats.add(m)
            elif tn == 'Terrain':
                tt = o.read_typetree()
                if not tt.get('m_Enabled', 1) or not active_h(tt['m_GameObject']['m_PathID']):
                    continue
                W = world_m(go2tf.get(tt['m_GameObject']['m_PathID']))
                terrains_out.append(bake_terrain(resolve_pptr(exts, tt.get('m_TerrainData')), W[:3, 3].tolist()))

    for mref, mrs, _, _ in tree_instances_out:
        used_meshes.add(mref)
        for m in mrs:
            used_mats.add(m)

    emit_progress('extract', len(levels), len(levels), "scenes read")
    emit_progress('save', 0, 3, "decoding meshes")
    mesh_idx = {}; mesh_meta = []
    for fn, pid in sorted(used_meshes):
        md = decode_mesh(fn, pid)
        if not md:
            continue
        i = len(mesh_meta)
        mesh_idx[f"{fn}:{pid}"] = i
        np.savez(
            os.path.join(OUT, 'meshes', f'm_{i}.npz'),
            pos=md['pos'], nrm=md['nrm'], uv=md['uv'],
            indices=md['indices'], submeshes=np.array(md['submeshes'], dtype=np.int32),
        )
        mesh_meta.append({'id': i, 'name': md['name'], 'bmin': md['bmin'], 'bmax': md['bmax'], 'nsub': len(md['submeshes'])})

    emit_progress('save', 1, 3, f"saved {len(mesh_meta)} meshes")
    mat_idx = {}; mat_meta = []
    for fn, pid in sorted(used_mats):
        if fn == '__builtin__' and pid == -999:
            info = {'name': '__water__', 'color': [0.22, 0.34, 0.37, 1.0], 'tex': None, 'avg': [0.22, 0.34, 0.37, 1.0],
                    'uv_scale': [1.0, 1.0], 'uv_off': [0.0, 0.0], 'cutout': False, 'cutoff': 0.0,
                    'transparent': False, 'water': True, 'foliage': False, 'decal': False}
        else:
            info = extract_material(fn, pid)
        if not info:
            continue
        mat_idx[f"{fn}:{pid}"] = len(mat_meta)
        mat_meta.append(info)

    emit_progress('save', 2, 3, f"saved {len(mat_meta)} materials")
    imids = []; imats = []; itree = []; ixforms = []
    for src, flag in ((instances, 0), (tree_instances_out, 1)):
        for mref, mrs, W, sb_range in src:
            mid = mesh_idx.get(f"{mref[0]}:{mref[1]}")
            if mid is None:
                continue
            ms = [mat_idx.get(f"{m[0]}:{m[1]}", -1) for m in mrs]
            if all(x < 0 for x in ms):
                continue
            if sb_range is not None:
                fsub, scnt = sb_range
                padded = [-1] * fsub + ms[:scnt]
                ms = padded
            imids.append(mid)
            imats.append(ms)
            itree.append(flag)
            ixforms.append(W.astype(np.float32))

    np.save(os.path.join(OUT, 'inst_xforms.npy'), np.stack(ixforms, axis=0))
    np.save(os.path.join(OUT, 'inst_mesh_ids.npy'), np.array(imids, dtype=np.int32))
    np.save(os.path.join(OUT, 'inst_is_tree.npy'), np.array(itree, dtype=np.uint8))
    json.dump(
        {'map': args.map, 'has_material_shaders': True, 'terrains': terrains_out, 'meshes': mesh_meta, 'materials': mat_meta, 'inst_mats': imats},
        open(os.path.join(OUT, 'scene.json'), 'w'),
    )
    emit_progress('save', 3, 3, f"cache saved ({len(imids)} instances)")
    print(
        f"Extracted {len(imids)} instances ({sum(itree)} tree parts, {len(mesh_meta)} meshes, {len(mat_meta)} mats; "
        f"mesh_stats={mesh_stats}) in {time.time()-t0:.1f}s -> {OUT}",
        flush=True,
    )


if __name__ == '__main__':
    main()
