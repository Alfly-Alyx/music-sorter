# Icône : dossier avec une note de musique
from PIL import Image, ImageDraw
def dessine(n):
    s = 4; N = n * s
    im = Image.new('RGBA', (N, N), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    r = N * 0.06
    d.rounded_rectangle([N*.06, N*.16, N*.46, N*.34], r, fill=(222, 160, 40))
    d.rounded_rectangle([N*.06, N*.24, N*.94, N*.88], r, fill=(245, 188, 66))
    d.rounded_rectangle([N*.06, N*.32, N*.94, N*.88], r, fill=(250, 204, 92))
    c = (40, 70, 140)
    w = N * .07
    d.rectangle([N*.56, N*.40, N*.56 + w, N*.74], fill=c)
    d.polygon([(N*.56, N*.40), (N*.78, N*.46), (N*.78, N*.54), (N*.56 + w, N*.48)], fill=c)
    d.ellipse([N*.38, N*.66, N*.60, N*.82], fill=c)
    return im.resize((n, n), Image.LANCZOS)
tailles = [16, 24, 32, 48, 64, 128, 256]
im = dessine(256)
im.save('icone.ico', sizes=[(t, t) for t in tailles])
dessine(256).save('icone.png')
