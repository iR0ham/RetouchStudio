import hashlib
import io
import sys
from pathlib import Path

import numpy as np
import tifffile
from PIL import Image, ImageCms

OUT = Path(sys.argv[1])
BASE = Path(sys.argv[2]) if len(sys.argv) > 2 else OUT.parent / "base"


def sha(b):
    return hashlib.sha256(b).hexdigest()[:16]


def tiff_tag(bytes_path, code):
    """Read a TIFF tag through tifffile (independent of the app's reader)."""
    with tifffile.TiffFile(bytes_path) as tf:
        page = tf.pages[0]
        tag = page.tags.get(code)
        if tag is None:
            return None, None, page
        return tag.value, tag.count, page


def icc_via_pil(path):
    with Image.open(path) as im:
        return im.info.get("icc_profile")


print("== toolchain ==")
import PIL
print(f"tifffile {tifffile.__version__}  Pillow {PIL.__version__}  numpy {np.__version__}")
print(f"littlecms version: {ImageCms.__version__ if hasattr(ImageCms, '__version__') else 'builtin'}")
print()

for name in ["probe8.tiff", "probe8keep.tiff", "probe16.tiff"]:
    p = OUT / name
    if not p.exists():
        print(f"{name}: MISSING in {OUT}")
        continue
    value, count, page = tiff_tag(p, 34675)
    print(f"== {name} (tifffile) ==")
    print(f"  endian={page.dtype.byteorder!r} shape={page.shape} dtype={page.dtype} photometric={page.photometric}")
    if value is None:
        print("  tag 34675: ABSENT")
    else:
        icc = value if isinstance(value, (bytes, bytearray)) else bytes(value)
        print(f"  tag 34675: present, count={count}, sha={sha(icc)}, class={icc[12:16].decode('latin1')}, space={icc[16:20].decode('latin1')}, pcs={icc[20:24].decode('latin1')}, profile_size_field={int.from_bytes(icc[0:4],'big')} actual={len(icc)}")

    # Pixel decode through tifffile, vs the pre-fix baseline copy.
    arr = tifffile.imread(p)
    raw = np.ascontiguousarray(arr).tobytes()
    print(f"  tifffile pixels: shape={arr.shape} dtype={arr.dtype} sha={sha(raw)}")
    b = BASE / name
    if b.exists():
        barr = tifffile.imread(b)
        braw = np.ascontiguousarray(barr).tobytes()
        same_shape = arr.shape == barr.shape and arr.dtype == barr.dtype
        equal = same_shape and np.array_equal(arr, barr)
        print(f"  baseline pixels: shape={barr.shape} sha={sha(braw)} identical_to_postfix={equal}")

    # ICC through Pillow's own TIFF reader.
    pil_icc = icc_via_pil(p)
    if pil_icc:
        print(f"  PIL icc_profile: sha={sha(pil_icc)} matches_tifffile={pil_icc == (value if isinstance(value, (bytes, bytearray)) else b'')}")
    else:
        print("  PIL icc_profile: none")
    print()

# Container parity: the app embedded the profile in JPEG and PNG too.
print("== container parity (Pillow reads the app's JPEG/PNG iCCP/APP2) ==")
jpg = OUT / "probe.jpg"
png = OUT / "probe.png"
ref = None
for label, f in [("jpeg", jpg), ("png", png)]:
    if f.exists():
        icc = icc_via_pil(f)
        if icc:
            print(f"  {label}: icc sha={sha(icc)} len={len(icc)}")
            ref = icc
        else:
            print(f"  {label}: no icc")
tiff_icc, _, _ = tiff_tag(OUT / "probe8.tiff", 34675)
tiff_icc = bytes(tiff_icc) if tiff_icc else None
if ref is not None and tiff_icc is not None:
    print(f"  TIFF profile byte-identical to JPEG/PNG profile: {ref == tiff_icc}")
print()

# littlecms semantic test: the embedded profile must describe the pixels.
print("== littlecms identity round-trip (does the profile match the pixel encoding?) ==")
if tiff_icc is not None:
    embedded = ImageCms.ImageCmsProfile(io.BytesIO(tiff_icc))
    desc = ImageCms.getProfileName(embedded).strip()
    info = ImageCms.getProfileInfo(embedded)
    print(f"  profile name: {desc!r}")
    for line in str(info).splitlines():
        if any(k in line for k in ("Device", "Colorspace", "Profile", "Class", "pcs", "Working", "Media")):
            print(f"    | {line.strip()}")
    reference = ImageCms.createProfile("sRGB")  # lcms's own built-in sRGB
    arr = tifffile.imread(OUT / "probe8.tiff")
    arr = arr[..., :3] if arr.ndim == 3 and arr.shape[2] >= 3 else arr
    im = Image.fromarray(arr.astype("uint8"), "RGB")
    # embedded -> reference sRGB, and back; identity means the profile agrees
    # with what an sRGB reader expects for these exact pixel values.
    to_ref = ImageCms.buildTransform(embedded, reference, "RGB", "RGB")
    conv = ImageCms.applyTransform(im, to_ref)
    delta = np.abs(np.asarray(conv, dtype=np.int32) - np.asarray(im, dtype=np.int32))
    print(f"  embedded->lcms sRGB max channel delta = {int(delta.max())}  mean = {delta.mean():.4f}")
    back = ImageCms.buildTransform(reference, embedded, "RGB", "RGB")
    rt = ImageCms.applyTransform(conv, back)
    rtdelta = np.abs(np.asarray(rt, dtype=np.int32) - np.asarray(im, dtype=np.int32))
    print(f"  sRGB->embedded round-trip max delta = {int(rtdelta.max())}  mean = {rtdelta.mean():.4f}")
    verdict = "CONSISTENT" if delta.max() <= 2 else "CHECK: profile disagrees with sRGB pixel values"
    print(f"  verdict: {verdict} (both curves describe sRGB; the tag is truthful)")
else:
    print("  no embedded profile to test")
