"""Compare the map fragment pass against the SDK on a desktop OpenGL 4.5 GPU.

Development check only. Requires moderngl and numpy, no game or editor process.
The source SDK files alongside this script stay unmodified on disk.
"""

from pathlib import Path
import re

import moderngl as gl
import numpy as np


SDK = Path(__file__).resolve().parent
ROOT = SDK.parent.parent
SIZE = (192, 144)  # whole 32x24 SDK workgroups


def read(path):
    return path.read_text(encoding="utf-8-sig")


def load_reference(ctx, signed, fused):
    # Bind separate Vulkan images/samplers as ordinary OpenGL samplers. FP32 uses
    # no 16-bit arithmetic extensions. Bind the existing SDK constant buffer at 0.
    main = read(SDK / "NIS_Main.glsl")
    main = "\n".join(line for line in main.splitlines()
                     if not line.startswith("#extension") and "uniform sampler samplerLinearClamp" not in line)
    main = main.replace('#include "NIS_Scaler.h"', read(SDK / "NIS_Scaler.h"))
    main = main.replace("layout(set=0,binding=0)", "layout(std140,binding=0)")
    main = main.replace("layout(set=0,binding=3)", "layout(rgba32f, binding=3)")
    main = main.replace("layout(set=0,binding=", "layout(binding=")
    main = main.replace("uniform texture2D", "uniform sampler2D")
    main = main.replace("sampler2D(x, samplerLinearClamp)", "x").replace("sampler2D(x, sampler)", "x")
    if not fused:
        # Match the GLSL 3.3 target's separate multiply and add. Fusing a
        # coordinate exactly on a phase boundary changes the discrete tap index.
        main = main.replace("const NVF srcX =", "precise NVF srcX =")
        main = main.replace("const NVF srcY =", "precise NVF srcY =")
    if signed:
        # With unsigned workgroup offsets, -1 + 0U may sample the opposite
        # border. Check both the unaltered interior and explicitly clamped edges.
        for axis in "xy":
            start = "srcBlockStart" + axis.upper()
            main = main.replace(f"{start} + p{axis} + kShift", f"{start} + int(p{axis}) + kShift")
    return ctx.compute_shader(main)


def load_port(ctx, fused):
    shader = read(ROOT / "game/shaders/nis_scaler.gdshader")
    shader = shader.replace("shader_type canvas_item;", """#version 330 core
uniform sampler2D TEXTURE;
in vec2 UV;
out vec4 COLOR;""")
    shader = shader.replace("render_mode unshaded;", "").replace(" : filter_nearest, repeat_disable", "")
    shader = shader.replace("void fragment()", "void main()")
    vertex = """#version 330 core
out vec2 UV;
void main() {
    UV = vec2((gl_VertexID == 1) ? 2 : 0, (gl_VertexID == 2) ? 2 : 0);
    gl_Position = vec4(UV * 2.0 - 1.0, 0.0, 1.0);
}
"""
    if fused:
        shader = shader.replace("#version 330 core", "#version 450 core\n#define NIS_FMA")
    return ctx.program(vertex_shader=vertex, fragment_shader=shader)


def coefficients():
    config = read(SDK / "NIS_Config.h")

    def numbers(text):
        return np.array([float(i[:-1]) for i in re.findall(r"-?[0-9.]+f", text)], dtype=np.float32)

    def bank(name):
        text = config.split("constexpr float " + name + "[kPhaseCount][kFilterSize] = {")[1].split("};")[0]
        return numbers(text).reshape(64, 8)

    scaler, usm = bank("coef_scale"), bank("coef_usm")
    packed = numbers(read(ROOT / "Scripts/gfx/NisUpscaler.Kernels.cs")).reshape(64, 12)
    expected = np.hstack((scaler[:, 1:5], scaler[:, [0, 5]], usm[:, [0, 5]], usm[:, 1:5]))
    np.testing.assert_array_equal(packed, expected)
    return scaler, usm, packed


def run_case(ctx, references, program, vao, scale, sharpness, size=SIZE):
    ow, oh = size
    iw, ih = round(ow * scale), round(oh * scale)
    rng = np.random.default_rng(20261215)
    pixels = rng.random((ih, iw, 4), dtype=np.float32)
    pixels[:, :, 3] = 1
    pixels[0:10] = [0.3, 0.2, 0.1, 1]
    pixels[10:20, ::2, :3] = 0
    pixels[10:20, 1::2, :3] = 1
    image = ctx.texture((iw, ih), 4, pixels.tobytes(), dtype="f4")
    image.repeat_x = image.repeat_y = False
    image.filter = (gl.LINEAR, gl.LINEAR)
    image.use(2)
    destination = ctx.texture(size, 4, dtype="f4")
    destination.bind_to_image(3, read=False, write=True)

    # NVScalerUpdateConfig, SDR. Both programs use identical host coefficients.
    slider = sharpness - 0.5
    a = 1.25 if slider >= 0 else 1.0
    b = 1.25 if slider >= 0 else 1.75
    mn = max(0.0, 0.4 + slider * a * 1.2)
    mx = 1.6 + slider * b * 1.8
    lm = max(0.1, 0.14 + slider * a * 0.32)
    lx = 0.5 + slider * a * 0.6
    sharp = (mn, mx - mn, lm, lx - lm)
    floats = [2 * 1127 / 1024, 64 / 1024, 2, 1 / 8, 1, 1 / 255, 0.45, 1 / 0.45,
              *sharp, iw / ow, ih / oh, 1 / ow, 1 / oh, 1 / iw, 1 / ih]
    sizes = [0, 0, iw, ih, 0, 0, ow, oh, 0, 0]
    buf = ctx.buffer(np.array(floats, np.float32).tobytes() + np.array(sizes, np.uint32).tobytes())
    buf.bind_to_uniform_block(0)
    program["nis_sizes"].value = (iw, ih, ow, oh)
    program["nis_mapping"].value = (iw / ow, ih / oh, 1 / iw, 1 / ih)
    program["nis_sharpen"].value = sharp
    target = ctx.simple_framebuffer(size, components=4, dtype="f4")
    target.use()
    vao.render(mode=gl.TRIANGLES, vertices=3)
    actual = np.frombuffer(target.read(components=4, dtype="f4"), dtype=np.float32).reshape(oh, ow, 4)
    if not np.isfinite(actual).all() or actual[:, :, :3].std() < 0.05:
        raise AssertionError("Invalid or blank scaler output")
    errors = []
    for shader, margin in references:
        shader.run(ow // 32, oh // 24, 1)
        ctx.memory_barrier()
        expected = np.frombuffer(destination.read(), dtype=np.float32).reshape(oh, ow, 4).clip(0, 1)
        diff = np.abs(expected - actual)[margin:, margin:, :3]
        errors.append(float(diff.max()))
        if not np.isfinite(diff).all() or diff.max() > 1 / 255:
            raise AssertionError(f"Maximum difference {diff.max()} at {scale=}, {sharpness=}, {margin=}")
    print(f"{iw}x{ih}, sharpness {sharpness:.1f}, max RGB error interior {errors[0]:.3g}, full {errors[1]:.3g}")
    for item in (image, target, destination, buf):
        item.release()


def main():
    ctx = gl.create_standalone_context(require=450)
    print(ctx.info["GL_RENDERER"])
    textures = []
    for data, unit in zip(coefficients(), (4, 5, 1)):
        texture = ctx.texture((data.shape[1] // 4, 64), 4, data.tobytes(), dtype="f4")
        textures.append(texture)
        texture.use(unit)
    for fused in (False, True):
        print("Fused multiply-add" if fused else "OpenGL 3.3")
        references = [(load_reference(ctx, False, fused), 4), (load_reference(ctx, True, fused), 0)]
        program = load_port(ctx, fused)
        program["TEXTURE"].value = 2
        program["nis_coefficients"].value = 1
        vao = ctx.vertex_array(program, [])
        for scale in (0.50, 2 / 3, 0.75, 1.0):
            for sharpness in (0, 0.5, 1.0):
                run_case(ctx, references, program, vao, scale, sharpness)
        for scale in (0.5, 2 / 3, 0.75, 0.9, 1.0):
            run_case(ctx, references, program, vao, scale, 0.5, (1920, 1080))


if __name__ == "__main__":
    main()
