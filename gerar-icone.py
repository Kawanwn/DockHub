#!/usr/bin/env python3
"""DockHub PC — ícone Vidro modernizado (1.9.40): squircle
azul Windows 11 -> roxo com 4 tiles limpos (azul claro, azul, lilás
e branco pérola), sem brilho exagerado, redesenhado por tamanho pra
barra do Windows: nos pequenos os tiles crescem pra contar os quatro
a 24/32/40/48px sem virar mancha. Nada de resize do mestre."""
from PIL import Image, ImageDraw, ImageFilter
import os

AQUI = os.path.dirname(os.path.abspath(__file__))
ASSETS = os.path.join(AQUI, "Assets")

# tamanho -> (margem da placa, raio da placa, início dos tiles,
#             lado do tile, vão, raio do tile, borda do tile)
# Geometria alinhada à grade de pixels de cada tamanho. No mestre
# (1024) as proporções são as do ícone do Android; quanto menor,
# maiores os tiles em relação à placa.
GEO = {
    16:   (0.5, 4,   2,   5,   2,  1.5, 1.0),
    20:   (0.5, 5,   3,   6,   2,  2,   1.0),
    24:   (0.5, 6,   3,   8,   2,  2.5, 1.0),
    32:   (0.5, 7,   4,   11,  2,  3,   1.5),
    40:   (0.5, 9,   5,   14,  2,  4,   1.5),
    48:   (0.5, 11,  6,   17,  2,  5,   2.0),
    64:   (1,   15,  9,   21,  4,  6,   2.0),
    256:  (4,   58,  56,  64,  16, 18,  5.0),
    1024: (16,  232, 267, 222, 42, 62,  14.0),
}

# tiles na ordem: superior-esquerdo, superior-direito,
# inferior-esquerdo, inferior-direito (branco pérola, como no app)
# (preenchimento topo, preenchimento base, borda luminosa)
TILES = [
    ((76, 194, 255),  (43, 136, 216),  (153, 235, 255)),   # azul claro Win11
    ((43, 136, 216),  (0, 103, 192),   (108, 203, 255)),   # azul Win11
    ((135, 100, 184), (94, 64, 140),   (196, 168, 232)),   # lilás
    ((255, 255, 255), (222, 234, 248), (255, 255, 255)),   # pérola
]
# nos tamanhos grandes o vidro fica mais translúcido, igual ao app
TILES_GRANDES = [
    ((76, 194, 255),  (43, 136, 216),  (153, 235, 255)),
    ((43, 136, 216),  (0, 103, 192),   (108, 203, 255)),
    ((135, 100, 184), (94, 64, 140),   (196, 168, 232)),
    ((255, 255, 255), (222, 234, 248), (255, 255, 255)),
]

def lerp(a, b, t):
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(3))

def gradiente_diag(s, paradas):
    """paradas: [(posição 0..1, cor RGB), ...] ao longo da diagonal."""
    n = min(s, 256)
    g = Image.new("RGB", (n, n)); px = g.load()
    for y in range(n):
        for x in range(n):
            t = (x + y) / (2 * (n - 1))
            for (p0, c0), (p1, c1) in zip(paradas, paradas[1:]):
                if t <= p1:
                    px[x, y] = lerp(c0, c1, (t - p0) / max(p1 - p0, 1e-9))
                    break
            else:
                px[x, y] = paradas[-1][1]
    return g.resize((s, s), Image.BILINEAR) if s != n else g

def gradiente_vert(w, h, c1, c2):
    n = min(h, 256)
    g = Image.new("RGB", (1, n)); px = g.load()
    for y in range(n):
        px[0, y] = lerp(c1, c2, y / max(n - 1, 1))
    return g.resize((w, h), Image.BILINEAR)

def mascara_arredondada(S, caixa, raio):
    m = Image.new("L", (S, S), 0)
    ImageDraw.Draw(m).rounded_rectangle(caixa, radius=raio, fill=255)
    return m

def desenhar(s):
    ss = 16 if s <= 64 else (4 if s <= 256 else 2)
    S = s * ss
    margem, raio_placa, inicio, lado, vao, raio_tile, borda = \
        [v * ss for v in GEO[s]]
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

    # placa squircle azul -> roxo, igual ao app
    placa = gradiente_diag(S, [(0.0, (0, 120, 212)),
                               (0.55, (32, 64, 150)),
                               (1.0, (94, 64, 160))]).convert("RGBA")
    masc_placa = mascara_arredondada(
        S, [margem, margem, S - 1 - margem, S - 1 - margem], raio_placa)
    img.paste(placa, (0, 0), masc_placa)
    d = ImageDraw.Draw(img)
    if s >= 32:  # fio de luz na borda da placa
        d.rounded_rectangle([margem, margem, S - 1 - margem, S - 1 - margem],
                            radius=raio_placa, outline=(190, 220, 255, 55),
                            width=max(1, round(ss * (1 if s < 64 else 2))))

    tiles = TILES_GRANDES if s >= 256 else TILES
    for i, (topo, base, cor_borda) in enumerate(tiles):
        tx = inicio + (i % 2) * (lado + vao)
        ty = inicio + (i // 2) * (lado + vao)
        caixa = [tx, ty, tx + lado - 1, ty + lado - 1]
        if s >= 64:  # sombra suave só nos grandes, não borra os pequenos
            sombra = Image.new("RGBA", (S, S), (0, 0, 0, 0))
            ImageDraw.Draw(sombra).rounded_rectangle(
                [tx, ty + ss * 2, tx + lado - 1, ty + lado - 1 + ss * 2],
                radius=raio_tile, fill=(8, 12, 36, 70))
            img.alpha_composite(sombra.filter(ImageFilter.GaussianBlur(ss * 2)))
            d = ImageDraw.Draw(img)
        # preenchimento de vidro: degradê vertical claro -> base
        corpo = gradiente_vert(S, S, topo, base).convert("RGBA")
        img.paste(corpo, (0, 0), mascara_arredondada(S, caixa, raio_tile))
        d = ImageDraw.Draw(img)
        # borda luminosa por dentro do tile
        inset = borda / 2
        d.rounded_rectangle(
            [tx + inset, ty + inset, tx + lado - 1 - inset, ty + lado - 1 - inset],
            radius=max(1, raio_tile - inset),
            outline=cor_borda + (255,), width=max(1, round(borda)))
    return img.resize((s, s), Image.LANCZOS)

def main():
    tamanhos = [16, 20, 24, 32, 40, 48, 64, 256]
    camadas = {s: desenhar(s) for s in tamanhos}
    camadas[256].save(os.path.join(ASSETS, "icone.ico"), format="ICO",
        sizes=[(s, s) for s in tamanhos],
        append_images=[camadas[s] for s in tamanhos[:-1]])
    desenhar(1024).save(os.path.join(ASSETS, "icone.png"))
    camadas[256].save(os.path.join(ASSETS, "icone-bandeja.png"))
    folha = Image.new("RGBA", (1500, 760), (18, 24, 40, 255))
    d = ImageDraw.Draw(folha)
    d.rectangle([0, 400, 1500, 760], fill=(232, 238, 245, 255))
    for base, cor in ((0, (200, 215, 240, 255)), (400, (40, 55, 75, 255))):
        x = 24
        for s in tamanhos:
            d.text((x, base + 14), f"{s}px", fill=cor)
            if s <= 64:
                folha.alpha_composite(camadas[s], (x, base + 40))
            amp = camadas[s].resize((s * 4, s * 4), Image.NEAREST) if s <= 64 \
                else camadas[s].resize((256, 256), Image.LANCZOS)
            folha.alpha_composite(amp, (x, base + 110))
            x += max(s, amp.width) + 26
    folha.convert("RGB").save("/tmp/icone-prova-1919.png")
    print("ico/png/bandeja gerados; prova em /tmp/icone-prova-1919.png")

if __name__ == "__main__":
    main()
