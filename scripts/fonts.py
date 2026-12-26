"""Regenerate the bundled UI font with fonttools 4.69. Inputs and licenses in README."""
from pathlib import Path
from fontTools.ttLib import TTFont
from fontTools.fontBuilder import FontBuilder
from fontTools.varLib.instancer import instantiateVariableFont
from fontTools.pens.recordingPen import DecomposingRecordingPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.pens.transformPen import TransformPen

res = Path("android/res")
for folder in ["raw", "font"]:
    (res / folder).mkdir(exist_ok=True)
for name in ["chill", "nunito"]:
    (res / "raw" / (name + "_license.txt")).write_bytes(Path("build", name + ".txt").read_bytes())

zh = TTFont("build/ChillRound.ttf")
en = instantiateVariableFont(TTFont("build/Nunito.ttf"), {"wght": 585})
sources = [(f.getBestCmap(), f.getGlyphSet(), f) for f in (en, zh)]
chars = set(range(32, 256))
for pattern in ["android/src/*.java", "windows/*.cs"]:
    for file in Path(".").glob(pattern):
        chars.update(map(ord, file.read_text(encoding="utf-8-sig")))
# Common device names, including GB 2312 first level Han characters.
for row in range(0xb0, 0xd8):
    for column in range(0xa1, 0xff):
        chars.update(map(ord, bytes([row, column]).decode("gb2312", "ignore")))
glyphs, metrics, cmap = {}, {}, {}
for code in [0] + sorted(chars):
    for table, glyphset, face in sources:
        if code and code not in table:
            continue
        name = table[code] if code else ".notdef"
        target = "uni%04X" % code if code else name
        scale = (1030 if face is en else 1000) / face["head"].unitsPerEm
        rec = DecomposingRecordingPen(glyphset)
        glyphset[name].draw(rec)
        pen = TTGlyphPen(None)
        rec.replay(TransformPen(pen, (scale, 0, 0, scale, 0, -12 if face is en else 0)))
        glyph = pen.glyph()
        glyph.recalcBounds(None)
        glyphs[target] = glyph
        metrics[target] = (round(face["hmtx"][name][0] * scale), getattr(glyph, "xMin", 0))
        if code:
            cmap[code] = target
        break
print("Glyphs", len(glyphs), "unsupported", "".join(chr(i) for i in sorted(chars - cmap.keys()) if i >= 256))
fb = FontBuilder(1000, isTTF=True)
fb.setupGlyphOrder(list(glyphs))
fb.setupCharacterMap(cmap)
fb.setupGlyf(glyphs)
fb.setupHorizontalMetrics(metrics)
fb.setupHorizontalHeader(ascent=925, descent=-225)
fb.setupNameTable(dict(familyName="Mashiro Rounded", styleName="Regular",
    uniqueFontIdentifier="MashiroRounded-Regular-1", fullName="Mashiro Rounded",
    psName="MashiroRounded-Regular", copyright="© 2023 ChillType. Copyright 2014 The Nunito Project Authors.",
    licenseDescription="SIL Open Font License, Version 1.1", licenseInfoURL="https://openfontlicense.org"))
fb.setupOS2(sTypoAscender=925, sTypoDescender=-225, usWinAscent=990, usWinDescent=260,
            usWeightClass=400, fsSelection=64, fsType=0)
fb.setupPost()
fb.font["head"].created = fb.font["head"].modified = 3900000000
fb.font.recalcTimestamp = False
fb.save(res / "font/rounded.ttf")
