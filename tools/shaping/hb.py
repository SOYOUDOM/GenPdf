import sys, uharfbuzz as hb
font_path, txt = sys.argv[1], sys.argv[2]
blob = hb.Blob.from_file_path(font_path); face = hb.Face(blob); font = hb.Font(face)
out=[]
for line in open(txt, encoding='utf-8').read().split('\n'):
    if not line: continue
    buf = hb.Buffer(); buf.add_str(line); buf.direction='ltr'; buf.script='Khmr'; buf.language='km'
    hb.shape(font, buf)
    out.append(' '.join(f"{i.codepoint}:{p.x_advance}:{p.x_offset}:{p.y_offset}" for i,p in zip(buf.glyph_infos, buf.glyph_positions)))
print('\n'.join(out))
