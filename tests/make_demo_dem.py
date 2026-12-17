import math, sys
W = H = 300; west, south, cell = 25.15, 39.80, 0.0004
with open(sys.argv[1], "w") as f:
    f.write(f"ncols {W}\nnrows {H}\nxllcorner {west}\nyllcorner {south}\ncellsize {cell}\nNODATA_value -9999\n")
    for r in range(H):
        y = (H - 1 - r) / H
        row = []
        for c in range(W):
            x = c / W
            z = 180 * math.exp(-((x - .55) ** 2 + (y - .6) ** 2) / .03) + 90 * math.exp(-((x - .2) ** 2 + (y - .3) ** 2) / .01) \
                + 25 * math.sin(x * 20) * math.cos(y * 17) + 40 * y
            row.append(f"{max(z, -2):.1f}")
        f.write(" ".join(row) + "\n")
