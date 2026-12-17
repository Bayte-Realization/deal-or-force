"""Rebuild the close-up container terminal from original geometric primitives.

Run with Python 3.9+ from any working directory. Palette values are linear RGB.
Coordinates match the distant model. Positive Y points inland.
"""
import json
import math
from pathlib import Path


OUTPUT = Path(__file__).resolve().parents[2] / "game/gfx/models/harbor_detail/30_container.json"
PALETTE = {
    "concrete": [.325, .325, .286],
    "curb": [.60, .553, .440],
    "asphalt": [.12, .142, .151],
    "chalk": [.86, .797, .638],
    "shade": [.048, .066, .078],
    "rubber": [.018, .029, .042],
    "steel": [.085, .133, .18],
    "slate": [.187, .266, .328],
    "alloy": [.439, .515, .537],
    "glass": [.045, .211, .302],
    "sky": [.29, .614, .702],
    "ivory": [.758, .649, .462],
    "amber": [.99, .421, .031],
    "lemon": [1, .691, .115],
    "oxide": [.589, .172, .017],
    "scarlet": [.797, .056, .031],
    "jade": [.025, .343, .327],
    "blue": [.043, .176, .448],
    "brick": [.58, .085, .041],
}


def terminal():
    parts = []

    def solid(material, x, y, z, width, depth, height, level=0, kind="box"):
        assert min(width, depth, height) > 0
        assert abs(x) + width / 2 <= .8 and abs(y) + depth / 2 <= .95 and -.02 <= z < z + height <= 1
        parts.append([kind, material, x, y, z, width, depth, height] + ([level] if level else []))

    def beam(material, a, b, width, level=0):
        assert math.dist(a, b) ** 2 > .00001 and 0 < width <= .25
        for x, y, z in (a, b):
            assert abs(x) + width <= .8 and abs(y) + width <= .95 and -.02 + width <= z <= 1 - width
        parts.append(["beam", material, *a, *b, level, width])

    # Concrete edge, rubber fenders and mooring bitts.
    solid("concrete", 0, -.063, .000, 1.216, .704, .056)
    solid("asphalt", 0, -.050, .056, 1.185, .653, .004)
    solid("curb", 0, -.397, .056, 1.216, .038, .015)
    solid("amber", 0, -.369, .060, 1.19, .009, .003)
    for i in range(9):
        x = -.552 + .138 * i
        solid("rubber", x, -.424, .006, .056, .025, .057)
        solid("steel", x, -.438, .012, .031, .005, .045)
        solid("rubber", x, -.396, .071, .049, .027, .005)
        solid("amber", x, -.396, .076, .023, .017, .024)
        solid("lemon", x, -.396, .100, .033, .023, .006)

    # Service lane and road markings. A broad arrow leads toward the crane.
    for y in (-.198, -.061):
        solid("chalk", -.267, y, .060, .625, .005, .002)
    for i in range(5):
        solid("curb", -.536 + .088 * i, -.131, .060, .046, .006, .002)
    solid("chalk", -.060, -.131, .060, .073, .009, .003)
    for side in (-1, 1):
        beam("chalk", (-.060, -.131 + side * .024, .061), (-.025, -.131, .061), .009)
    for i in range(6):
        solid("chalk", .053, -.184 + .021 * i, .060, .041, .009, .002)
    solid("amber", .556, -.114, .060, .009, .405, .002)

    # Twin pitched roofs with raised blue rooflights and a deep loading canopy.
    solid("shade", -.257, .100, .060, .589, .286, .003)
    solid("steel", -.276, .124, .061, .546, .246, .029)
    solid("slate", -.276, .124, .090, .540, .243, .117)
    for y in (.057, .190):
        solid("ivory", -.276, y, .207, .573, .133, .041, kind="roof")
        solid("chalk", -.276, y, .245, .575, .013, .008)
        for x in (-.467, -.341, -.215, -.089):
            solid("steel", x, y, .225, .099, .073, .027)
            solid("glass", x, y, .252, .089, .061, .011, kind="roof")
            solid("sky", x, y, .260, .090, .019, .005)
        for x in (-.533, -.404, -.278, -.152, -.025):
            for side in (-1, 1):
                beam("curb", (x, y + side * .066, .208), (x, y, .248), .005)
    for x in (-.475, -.342, -.209, -.076):
        solid("rubber", x, .001, .064, .109, .010, .105)
        solid("alloy", x, -.006, .079, .091, .009, .082)
        solid("glass", x, -.011, .129, .085, .005, .015)
        solid("amber", x, -.012, .068, .101, .006, .008)
        solid("sky", x, .001, .179, .116, .008, .016)
    solid("steel", -.276, -.022, .165, .564, .064, .009)
    solid("scarlet", -.276, -.054, .164, .566, .005, .012)
    for x in (-.546, -.006):
        solid("glass", x, .126, .125, .012, .225, .063)
        for y in (.018, .072, .126, .180, .234):
            solid("chalk", x, y, .093, .019, .008, .112)
        solid("sky", x, .126, .171, .015, .219, .009)

    # Rail tracks, cast contact shadows and the four travelling bogies.
    for y in (-.238, .061):
        solid("shade", .30, y, .060, .464, .052, .003)
        solid("alloy", .30, y, .063, .455, .012, .006)
        for x in (.156, .444):
            solid("rubber", x, y, .069, .124, .041, .028)
            solid("oxide", x, y, .097, .127, .045, .022)
            solid("amber", x, y, .119, .116, .042, .018)
            beam("amber", (x, y, .129), (x, -.082, .411), .039)
            solid("amber", x, y, .130, .035, .034, .277)
        solid("amber", .30, y, .288, .320, .040, .028)
        for x, sign in ((.156, 1), (.444, -1)):
            beam("oxide", (x, y, .181), (x + sign * .095, y, .294), .016)

    # Double lattice girder projecting over the water. Stay cables terminate
    # at the two mast heads and an inboard machinery house balances the jib.
    for x, sign in ((.156, -1), (.444, 1)):
        solid("oxide", x, -.270, .391, .046, .943, .018)
        solid("amber", x, -.270, .405, .048, .946, .022)
        solid("lemon", x, -.270, .475, .026, .946, .013)
        for i in range(14):
            y = -.738 + i * .067
            z1, z2 = (.421, .481) if i % 2 == 0 else (.481, .421)
            beam("amber", (x, y, z1), (x, y + .067, z2), .012)
        beam("amber", (x, -.207, .423), (x, -.087, .718), .029)
        beam("amber", (x, .044, .423), (x, -.087, .718), .029)
        for y in (-.688, -.422, .166):
            beam("steel", (x, -.087, .716), (x, y, .482), .010)
        solid("scarlet", x, -.087, .712, .039, .043, .023)
        solid("chalk", x, -.087, .735, .021, .021, .013)
        solid("scarlet", x, -.722, .426, .041, .034, .052)
        solid("chalk", x, -.682, .426, .041, .032, .052)
        # Inspection walkway outside the girder.
        solid("steel", x + sign * .038, -.27, .395, .031, .916, .011)
        solid("lemon", x + sign * .053, -.27, .415, .006, .916, .006)
        for y in (-.718, -.491, -.264, -.037, .178):
            solid("amber", x + sign * .053, y, .405, .007, .007, .015)
    solid("amber", .3, -.087, .681, .30, .044, .036)
    for y in (-.735, -.252, .166):
        solid("amber", .3, y, .398, .284, .032, .025)
    for i in range(5):
        solid("steel" if i % 2 else "lemon", .19 + .055 * i, -.735, .423, .049, .031, .008)
    solid("steel", .3, .108, .415, .264, .151, .086)
    solid("ivory", .3, .108, .501, .268, .157, .014)
    solid("glass", .3, .031, .451, .232, .008, .032)
    for x in (.225, .292, .359):
        solid("steel", x, .103, .515, .054, .102, .012)
        for y in (.073, .103, .133):
            solid("alloy", x, y, .527, .044, .012, .005)

    # Trolley, glazed operator cabin and the suspended empty twistlock frame.
    solid("steel", .3, -.582, .373, .312, .092, .035)
    solid("oxide", .3, -.582, .408, .219, .089, .041)
    solid("amber", .3, -.582, .449, .221, .095, .014)
    for x in (.252, .348):
        solid("steel", x, -.582, .463, .057, .062, .009)
    solid("ivory", .198, -.523, .307, .081, .085, .072)
    solid("glass", .198, -.523, .325, .086, .091, .042)
    solid("sky", .198, -.523, .357, .088, .093, .012)
    solid("chalk", .198, -.523, .372, .099, .107, .013)
    for x in (.213, .387):
        for y in (-.607, -.557):
            beam("rubber", (x, y, .377), (x, y, .201), .007)
        solid("amber", x, -.582, .176, .027, .097, .029)
    for y in (-.615, -.549):
        solid("lemon", .3, y, .184, .228, .015, .017)

    # Landside traffic control tower, inspection booth and dock light.
    for x, y, h in ((.052, .201, .294), (.537, .179, .173)):
        solid("shade", x + .012, y - .022, .060, .107, .130, .003)
        solid("steel", x, y, .062, .070, .082, h - .062)
        solid("amber", x - .035, y, .063, .007, .023, h - .065)
        solid("glass", x, y - .041, .082, .049, .009, .063)
        solid("alloy", x, y, h, .103, .114, .014)
        solid("glass", x, y, h + .014, .094, .103, .046)
        solid("sky", x, y, h + .046, .097, .106, .012)
        solid("ivory", x, y, h + .060, .111, .123, .014)
        solid("scarlet", x, y, h + .074, .015, .015, .052)
        solid("chalk", x, y, h + .126, .017, .017, .014)
    solid("steel", -.566, -.306, .060, .019, .020, .243)
    solid("steel", -.566, -.306, .302, .071, .031, .017)
    solid("lemon", -.566, -.322, .298, .066, .008, .016)

    # A short-wheelbase terminal tractor and a skeletal trailer, parked
    # between the loading doors and the container slots.
    solid("shade", -.351, -.138, .063, .280, .090, .003)
    solid("steel", -.358, -.131, .081, .279, .055, .014)
    for y in (-.163, -.099):
        for x in (-.477, -.442, -.309, -.250):
            solid("rubber", x, y, .066, .029, .016, .028)
            solid("alloy", x, y, .076, .012, .019, .010)
        solid("scarlet", -.407, y, .095, .180, .009, .013)
    for x in (-.492, -.323):
        solid("amber", x, -.131, .094, .015, .077, .012)
    solid("scarlet", -.255, -.131, .095, .064, .074, .034)
    solid("glass", -.254, -.131, .129, .056, .071, .031)
    solid("sky", -.226, -.131, .133, .004, .064, .021)
    solid("chalk", -.255, -.131, .160, .064, .077, .008)
    solid("amber", -.269, -.131, .168, .010, .041, .006)
    solid("steel", -.218, -.131, .094, .011, .075, .012)
    solid("alloy", -.291, -.157, .092, .009, .010, .075)

    def cargo(x, y, z, hue, level):
        if z < .1:
            solid("shade", x + .009, y - .013, .060, .229, .106, .003, level)
        solid(hue, x, y, z, .212, .089, .077, level)
        solid("steel", x - .107, y, z + .004, .005, .077, .069, level)
        for yy in (y - .018, y + .018):
            solid("alloy", x - .111, yy, z + .009, .004, .004, .060, level)
        for dx in (-.083, -.046, -.009, .028, .065):
            solid(hue, x + dx, y, z + .077, .009, .082, .005, level)
        solid("chalk", x + .076, y - .045, z + .045, .038, .003, .021, level)

    cargo(-.406, -.278, .063, "brick", 0)
    cargo(-.140, -.278, .063, "jade", 0)
    cargo(-.406, -.278, .146, "blue", .29)
    cargo(-.140, -.278, .146, "amber", .45)
    cargo(.299, -.105, .063, "brick", .61)
    cargo(.299, -.582, .098, "jade", .85)
    return parts


def main():
    parts = terminal()
    triangles = sum(6 if p[0] == "roof" else 12 for p in parts)
    print(f"{len(parts)} parts, {triangles} triangles")
    assert len(parts) <= 410 and triangles <= 5000
    assert all(p[1] in PALETTE and (len(p) == 8 or 0 <= p[8] <= 1) for p in parts)
    colors = ",\n".join(f'    "{name}": {json.dumps(rgb)}' for name, rgb in PALETTE.items())
    rows = ",\n".join("    " + json.dumps([round(v, 5) if isinstance(v, float) else v for v in p]) for p in parts)
    data = '{\n  "period": "container",\n  "palette": {\n' + colors + '\n  },\n  "parts": [\n' + rows + '\n  ]\n}\n'
    assert len(json.loads(data)["parts"]) == len(parts)
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    OUTPUT.write_bytes(data.encode("utf-8"))


if __name__ == "__main__":
    main()
