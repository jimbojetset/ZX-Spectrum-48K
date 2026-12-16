function createScreen(canvas) {
    const gl = canvas.getContext("webgl2", { alpha: false, antialias: false });
    if (!gl) {
        const context = canvas.getContext("2d", { alpha: false });
        const frame = context.createImageData(canvas.width, canvas.height);
        const bytes = new Uint8Array(frame.data.buffer);
        return {
            accelerated: false,
            draw(pixels) {
                pixels.copyTo(bytes);
                for (let i = 0; i < bytes.length; i += 4) {
                    const blue = bytes[i];
                    bytes[i] = bytes[i + 2];
                    bytes[i + 2] = blue;
                }
                context.putImageData(frame, 0, 0);
            }
        };
    }

    const width = canvas.width / 2, height = canvas.height / 2;
    const raster = new Uint8Array(width * height * 4);
    const program = gl.createProgram();

    function shader(type, source) {
        const part = gl.createShader(type);
        gl.shaderSource(part, source);
        gl.compileShader(part);
        if (!gl.getShaderParameter(part, gl.COMPILE_STATUS))
            throw new Error(gl.getShaderInfoLog(part));
        gl.attachShader(program, part);
        gl.deleteShader(part);
    }

    shader(gl.VERTEX_SHADER, `#version 300 es
        void main() {
            vec2 p = vec2(gl_VertexID == 1 ? 3.0 : -1.0, gl_VertexID == 2 ? 3.0 : -1.0);
            gl_Position = vec4(p, 0, 1);
        }`);

    // Match Host/CrtDisplay at twice the ULA resolution. Linear texture filtering
    // supplies the four neighbouring samples after narrowing the blend to half a pixel.
    shader(gl.FRAGMENT_SHADER, `#version 300 es
        precision highp float;
        uniform sampler2D raster;
        out vec4 colour;
        void main() {
            vec2 size = vec2(textureSize(raster, 0));
            vec2 screen = (gl_FragCoord.xy / size - 1.0) * vec2(1, -1);
            vec2 source = screen * (1.0 + vec2(0.03, 0.04) * screen.yx * screen.yx);
            if (any(greaterThan(abs(source), vec2(1)))) {
                colour = vec4(0, 0, 0, 1);
                return;
            }
            vec2 pixel = clamp((source + 1.0) * 0.5 * size - 0.5, vec2(0), size - 1.0);
            vec2 weight = clamp((fract(pixel) - 0.25) * 2.0, 0.0, 1.0);
            vec2 uv = (floor(pixel) + weight + 0.5) / size;
            float scanline = 1.0 - 0.0245 * (1.0 - cos(3.14159265 * pixel.y));
            float shade = clamp(1.03 - 0.13 * dot(screen, screen), 0.75, 1.03);
            // The SDL ARGB words are stored in BGRA byte order in WebAssembly.
            colour = vec4(texture(raster, uv).bgr * (round(256.0 * scanline * shade) / 256.0), 1);
        }`);
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS))
        throw new Error(gl.getProgramInfoLog(program));
    gl.useProgram(program);
    gl.bindTexture(gl.TEXTURE_2D, gl.createTexture());
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    gl.texStorage2D(gl.TEXTURE_2D, 1, gl.RGBA8, width, height);

    return {
        accelerated: true,
        draw(pixels) {
            pixels.copyTo(raster);
            gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, raster);
            gl.drawArrays(gl.TRIANGLES, 0, 3);
        }
    };
}
