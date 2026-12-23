using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Merch.Core;
using Merch.Rendering;
using static Avalonia.OpenGL.GlConsts;

namespace Merch.Desktop.Avalonia;

internal enum AcrylicLayoutMode { Dual, Front, Back }

/// <summary>
/// Studio-grade hardware-accelerated 3D Acrylic viewer (Avalonia OpenGlControlBase: D3D11/ANGLE on Windows, OpenGL on macOS/Linux).
/// Physical manufacturing fidelity:
/// - Exact factory .ai cubic Bezier die-lines (rounded corners everywhere except PASS bottom-right 45° chamfer!)
/// - Front-only razor-crisp 45° micro-bevel chamfer; flat 90° straight back edge
/// - Side-wall TIR internal reflection (n = 1.49) projecting inner edge artwork up through the clear 4mm wall
/// - Pure glassy inner hole walls (zero cross-bleed)
/// - Dual front+back independent/synced acrylic cards with physical UV-printed sandwich layers
/// - Physics-scaled "near sharp, far soft" textGhost &amp; dual-axis Gaussian backdrop cast shadows
/// - Offscreen GL FBO export matching preview identically
/// </summary>
internal sealed class AcrylicGlControl : OpenGlControlBase
{
    private const int GlRgba = 0x1908;
    private const int GlUnsignedByte = 0x1401;
    private const int GlTexture2D = 0x0DE1;
    private const int GlTextureMinFilter = 0x2801;
    private const int GlTextureMagFilter = 0x2800;
    private const int GlTextureWrapS = 0x2802;
    private const int GlTextureWrapT = 0x2803;
    private const int GlLinear = 0x2601;
    private const int GlLinearMipmapLinear = 0x2703;
    private const int GlClampToEdge = 0x812F;
    private const int GlBlend = 0x0BE2;
    private const int GlDepthTest = 0x0B71;
    private const int GlOne = 1;
    private const int GlOneMinusSrcAlpha = 0x0303;
    private const int GlCullFace = 0x0B44;
    private const int GlBack = 0x0405;
    private const int GlColorBufferBit = 0x00004000;
    private const int GlDepthBufferBit = 0x00000100;
    private const int GlArrayBuffer = 0x8892;
    private const int GlStaticDraw = 0x88E4;
    private const int GlFloat = 0x1406;
    private const int GlTriangles = 0x0004;
    private const int GlFragmentShader = 0x8B30;
    private const int GlVertexShader = 0x8B31;
    private const int GlTexture0 = 0x84C0;
    private const int GlTexture1 = 0x84C1;
    private const int GlPackAlignment = 0x0D05;
    private const int GlUnpackAlignment = 0x0CF5;
    private const int GlLinkStatus = 0x8B82;
    private const int GlColorAttachment0 = 0x8CE0;
    private const int GlDepthAttachment = 0x8D00;
    private const int GlRenderbuffer = 0x8D41;
    private const int GlDepthComponent16 = 0x81A5;
    private const int GlFramebufferComplete = 0x8CD5;

    private delegate void GlGenerateMipmapDel(int target);
    private delegate void GlUniformMatrix4fvDel(int location, int count, int transpose, IntPtr value);
    private delegate void GlUniform3fDel(int location, float x, float y, float z);
    private delegate void GlUniform2fDel(int location, float x, float y);
    private delegate void GlUniform1iDel(int location, int x);
    private delegate void GlUniform1fDel(int location, float x);
    private delegate void GlBlendFuncDel(int sfactor, int dfactor);
    private delegate void GlCullFaceDel(int mode);
    private delegate void GlPixelStoreiDel(int pname, int param);
    private delegate void GlDepthMaskDel(int flag);
    private delegate void GlReadPixelsDel(int x, int y, int width, int height, int format, int type, IntPtr pixels);
    private delegate void GlRenderbufferStorageDel(int target, int internalformat, int width, int height);
    private delegate void GlFramebufferRenderbufferDel(int target, int attachment, int renderbuffertarget, int renderbuffer);
    private delegate int GlCheckFramebufferStatusDel(int target);
    private delegate void GlGenRenderbuffersDel(int n, IntPtr renderbuffers);
    private delegate void GlBindRenderbufferDel(int target, int renderbuffer);
    private delegate void GlDeleteRenderbuffersDel(int n, IntPtr renderbuffers);
    private delegate void GlGetProgramivDel(int program, int pname, IntPtr values);

    private sealed record PendingExport(int Size, bool ShowShadow, TaskCompletionSource<RgbaBuffer> Tcs);

    private int _program;
    private int _shadowProg;
    private int _shadowBlurProg;
    private int _vaoFront, _vboFront;
    private int _vaoBack, _vboBack;
    private int _vaoFrontBev, _vboFrontBev;
    private int _vaoEdges, _vboEdges;
    private int _vaoQuad, _vboQuad;
    private int _capVertCount, _capBevVertCount, _edgeVertCount;

    private int _texTop, _texMid, _texWhiteInk, _texBack, _texGhost, _texShadow;
    private int _fboShadowA, _texShadowA, _fboShadowB, _texShadowB;
    private int _shadowBufW, _shadowBufH;
    private float _lastShadowSigmaMm = -1f;
    private bool _shadowDirty = true;
    private bool _glReady, _glFailed;
    private bool _meshDirty = true, _texDirty = true;

    private GlGenerateMipmapDel? _glGenerateMipmap;
    private GlUniformMatrix4fvDel? _glUniformMatrix4fv;
    private GlUniform3fDel? _glUniform3f;
    private GlUniform2fDel? _glUniform2f;
    private GlUniform1iDel? _glUniform1i;
    private GlUniform1fDel? _glUniform1f;
    private GlBlendFuncDel? _glBlendFunc;
    private GlCullFaceDel? _glCullFace;
    private GlPixelStoreiDel? _glPixelStorei;
    private GlDepthMaskDel? _glDepthMask;
    private GlReadPixelsDel? _glReadPixels;
    private GlRenderbufferStorageDel? _glRenderbufferStorage;
    private GlFramebufferRenderbufferDel? _glFramebufferRenderbuffer;
    private GlCheckFramebufferStatusDel? _glCheckFramebufferStatus;
    private GlGenRenderbuffersDel? _glGenRenderbuffers;
    private GlBindRenderbufferDel? _glBindRenderbuffer;
    private GlDeleteRenderbuffersDel? _glDeleteRenderbuffers;

    // Main shader uniforms
    private int _uMvp = -1, _uModel = -1, _uEye = -1, _uLight = -1, _uRimLight = -1;
    private int _uTex = -1, _uTexBack = -1, _uPassMode = -1, _uZOffset = -1, _uUvOffset = -1, _uFlipBackU = -1;
    private int _uExposure = -1, _uThickness = -1, _uCardSize = -1, _uGhostAlpha = -1;
    // Shadow shader uniforms
    private int _sMvp = -1, _sTex = -1, _sAlpha = -1;
    // Separable Gaussian shadow blur shader uniforms
    private int _bTex = -1, _bMode = -1, _bPad = -1, _bDir = -1;
    private const float ShadowPad = 0.22f;

    private string _templateId = "ram";
    private ContourMeshBuilder.AcrylicSlabMesh? _mesh;
    private AcrylicTexturePrep.SandwichTextures? _sandwich;
    private float _thicknessMm = 4f;
    private float _backdropDistanceMm = 8f;
    private AcrylicLayoutMode _layoutMode = AcrylicLayoutMode.Dual;
    private float _frontAngleDeg, _backAngleDeg;
    private float _lightAngleDeg = 135f;
    private float _exposure = 0.50f;
    private bool _showBackdropShadow = true;
    private float _camYaw = 0.09f, _camPitch = 0.04f, _camDistance = 240f;
    private float _panX, _panY;

    private PendingExport? _pendingExport;

    public bool IsHardwareActive => _glReady && !_glFailed;
    public event Action? FallbackRequired;

    public AcrylicGlControl()
    {
        IsHitTestVisible = false;
    }

    public void SetCamera(float yaw, float pitch, float distance, float panX = 0f, float panY = 0f)
    {
        _camYaw = yaw;
        _camPitch = Math.Clamp(pitch, -1.35f, 1.35f);
        _camDistance = Math.Clamp(distance, 55f, 1400f);
        _panX = panX;
        _panY = panY;
        RequestNextFrameRendering();
    }

    public void SetParams(AcrylicLayoutMode layout, float thicknessMm, float backdropMm,
        float frontAngleDeg, float backAngleDeg, float lightAngleDeg, float exposure, bool showShadow, bool rebuildMesh = false)
    {
        bool thickChanged = MathF.Abs(thicknessMm - _thicknessMm) > 0.04f;
        _layoutMode = layout;
        _thicknessMm = Math.Clamp(thicknessMm, 1f, 12f);
        _backdropDistanceMm = Math.Clamp(backdropMm, 1f, 40f);
        _frontAngleDeg = frontAngleDeg;
        _backAngleDeg = backAngleDeg;
        _lightAngleDeg = lightAngleDeg;
        _exposure = Math.Clamp(exposure, 0.15f, 1.6f);
        _showBackdropShadow = showShadow;
        if (thickChanged || rebuildMesh)
            _meshDirty = true;
        RequestNextFrameRendering();
    }

    public void SetScene(string templateId, ContourMeshBuilder.AcrylicSlabMesh mesh, AcrylicTexturePrep.SandwichTextures sandwich, float thicknessMm)
    {
        _templateId = templateId;
        _mesh = mesh;
        _sandwich = sandwich;
        _thicknessMm = Math.Clamp(thicknessMm, 1f, 12f);
        _meshDirty = true;
        _texDirty = true;
        RequestNextFrameRendering();
    }

    public Task<RgbaBuffer> ExportFrameAsync(int size, bool showShadow)
    {
        if (!_glReady || _glFailed)
            return Task.FromException<RgbaBuffer>(new InvalidOperationException("GL context unavailable."));
        if (_pendingExport is not null)
            return Task.FromException<RgbaBuffer>(new InvalidOperationException("Another 3D export is already in progress."));
        var tcs = new TaskCompletionSource<RgbaBuffer>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingExport = new PendingExport(Math.Clamp(size, 256, 2048), showShadow, tcs);
        RequestNextFrameRendering();
        return tcs.Task;
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        try
        {
            _glGenerateMipmap = BindProc<GlGenerateMipmapDel>(gl, "glGenerateMipmap");
            _glUniformMatrix4fv = BindProc<GlUniformMatrix4fvDel>(gl, "glUniformMatrix4fv");
            _glUniform3f = BindProc<GlUniform3fDel>(gl, "glUniform3f");
            _glUniform2f = BindProc<GlUniform2fDel>(gl, "glUniform2f");
            _glUniform1i = BindProc<GlUniform1iDel>(gl, "glUniform1i");
            _glUniform1f = BindProc<GlUniform1fDel>(gl, "glUniform1f");
            _glBlendFunc = BindProc<GlBlendFuncDel>(gl, "glBlendFunc");
            _glCullFace = BindProc<GlCullFaceDel>(gl, "glCullFace");
            _glPixelStorei = BindProc<GlPixelStoreiDel>(gl, "glPixelStorei");
            _glDepthMask = BindProc<GlDepthMaskDel>(gl, "glDepthMask");
            _glReadPixels = BindProc<GlReadPixelsDel>(gl, "glReadPixels");
            _glRenderbufferStorage = BindProc<GlRenderbufferStorageDel>(gl, "glRenderbufferStorage");
            _glFramebufferRenderbuffer = BindProc<GlFramebufferRenderbufferDel>(gl, "glFramebufferRenderbuffer");
            _glCheckFramebufferStatus = BindProc<GlCheckFramebufferStatusDel>(gl, "glCheckFramebufferStatus");
            _glGenRenderbuffers = BindProc<GlGenRenderbuffersDel>(gl, "glGenRenderbuffers");
            _glBindRenderbuffer = BindProc<GlBindRenderbufferDel>(gl, "glBindRenderbuffer");
            _glDeleteRenderbuffers = BindProc<GlDeleteRenderbuffersDel>(gl, "glDeleteRenderbuffers");

            bool es = GlVersion.Type == GlProfileType.OpenGLES;
            string hdr = es ? "#version 300 es\nprecision highp float;\n" : "#version 330 core\n";

            string vertSrc = hdr + """
                layout(location = 0) in vec3 aPos;
                layout(location = 1) in vec3 aNorm;
                layout(location = 2) in vec2 aUv;
                layout(location = 3) in vec2 aArtUv;
                layout(location = 4) in float aSurfType;
                uniform mat4 uMvp;
                uniform mat4 uModel;
                uniform float uZOffset;
                uniform vec2 uUvOffset;
                uniform float uFlipBackU;
                out vec3 vWorldPos;
                out vec3 vWorldNorm;
                out vec3 vLocalPos;
                out vec3 vLocalNorm;
                out vec2 vUv;
                out vec2 vArtUv;
                out float vSurfType;
                void main() {
                    vec3 localP = vec3(aPos.x, aPos.y, aPos.z + uZOffset);
                    vec4 wp = uModel * vec4(localP, 1.0);
                    vWorldPos = wp.xyz;
                    vWorldNorm = normalize(mat3(uModel) * aNorm);
                    vLocalPos = localP;
                    vLocalNorm = normalize(aNorm);
                    vec2 uv = aUv + uUvOffset;
                    if (uFlipBackU > 0.5) uv.x = 1.0 - uv.x;
                    vUv = uv;
                    vArtUv = aArtUv;
                    vSurfType = aSurfType;
                    gl_Position = uMvp * vec4(localP, 1.0);
                }
                """;

            string fragSrc = hdr + """
                in vec3 vWorldPos;
                in vec3 vWorldNorm;
                in vec3 vLocalPos;
                in vec3 vLocalNorm;
                in vec2 vUv;
                in vec2 vArtUv;
                in float vSurfType;
                uniform vec3 uEye;
                uniform vec3 uLight;
                uniform vec3 uRimLight;
                uniform sampler2D uTex;
                uniform sampler2D uTexBack;
                uniform int uPassMode;
                uniform float uExposure;
                uniform float uThickness;
                uniform vec2 uCardSize;
                uniform float uFlipBackU;
                uniform float uGhostAlpha;
                out vec4 fragColor;

                float softboxEnv(vec3 R) {
                    float band1 = smoothstep(0.32, 0.85, dot(R, normalize(vec3(-0.45, 0.65, 0.60))));
                    float band2 = smoothstep(0.45, 0.90, dot(R, normalize(vec3(0.65, 0.25, 0.70))));
                    float topLight = smoothstep(0.15, 0.90, R.y) * 0.55;
                    float edgeStrip = pow(1.0 - abs(R.z), 3.0) * 0.35;
                    return band1 * 0.85 + band2 * 0.55 + topLight + edgeStrip;
                }

                void main() {
                    vec3 N = normalize(vWorldNorm);
                    vec3 V = normalize(uEye - vWorldPos);
                    if (!gl_FrontFacing) N = -N;
                    vec3 L = normalize(uLight);
                    vec3 L2 = normalize(uRimLight);
                    vec3 H = normalize(L + V);
                    vec3 R = reflect(-V, N);
                    float ndl = max(dot(N, L), 0.0);
                    float ndl2 = max(dot(N, L2), 0.0);
                    float ndv = max(dot(N, V), 0.0);
                    float env = softboxEnv(R);
                    float expGain = mix(0.65, 1.38, clamp(uExposure, 0.15, 1.6) / 1.0);
                    float fresnel = 0.039 + (1.0 - 0.039) * pow(1.0 - ndv, 4.0);

                    if (uPassMode == 0) {
                        // Surface types: 0 = outer straight wall (TIR artwork reflection), 1 = front micro-bevel, 2 = inner hole wall
                        if (vSurfType > 1.5) {
                            // Pure crystal-clear punched hole wall (zero outer artwork cross-bleed!)
                            float specH = pow(max(dot(N, H), 0.0), 48.0) * 0.85;
                            vec3 tintH = vec3(0.86, 0.93, 0.99);
                            float litH = (0.36 + 0.42 * ndl + 0.24 * ndl2 + env * 0.35) * expGain;
                            float aH = clamp(0.24 + fresnel * 0.45 + specH * 0.28, 0.20, 0.82);
                            vec3 rgbH = clamp(tintH * litH * aH + vec3(specH) * 0.85, 0.0, aH);
                            fragColor = vec4(rgbH, aH);
                        }
                        else if (vSurfType > 0.5) {
                            // Front-only 45° micro-bevel chamfer: unmistakable crisp studio gleam line (Image 3!)
                            float specB = pow(max(dot(N, H), 0.0), 56.0) * 1.15;
                            float specB2 = pow(max(dot(N, normalize(L2 + V)), 0.0), 28.0) * 0.55;
                            vec3 tintB = vec3(0.92, 0.96, 1.00);
                            float litB = (0.58 + 0.42 * ndl + 0.28 * ndl2 + env * 0.48) * expGain;
                            float aB = clamp(0.42 + fresnel * 0.44 + (specB + specB2) * 0.30, 0.35, 0.94);
                            vec3 rgbB = clamp(tintB * litB * aB + vec3(specB + specB2) * 0.95, 0.0, aB);
                            fragColor = vec4(rgbB, aB);
                        }
                        else {
                            // Outer vertical wall with TIR internal reflection (n = 1.49) projecting edge artwork!
                            float zNorm = clamp((vLocalPos.z + uThickness * 0.5) / max(0.5, uThickness), 0.0, 1.0);
                            vec2 n2 = normalize(vLocalNorm.xy + vec2(1e-5, 0.0));
                            // Inward distance band 0.1..1.2 mm scaled along thickness (stretched refraction like Image 3!)
                            float bandMm = mix(0.12, 1.25, zNorm);
                            vec2 inwardUv = vec2(-n2.x, n2.y) * (bandMm / max(vec2(1.0), uCardSize));
                            vec2 sampleUv = clamp(vArtUv + inwardUv, vec2(0.002), vec2(0.998));

                            vec2 backUv = sampleUv;
                            if (uFlipBackU > 0.5) backUv.x = 1.0 - backUv.x;
                            // Note: back texture is oriented left-to-right on back face, mirror X to align with front contour edge
                            vec2 alignedBackUv = vec2(1.0 - backUv.x, backUv.y);

                            vec4 midCol = texture(uTex, sampleUv);
                            vec4 backCol = texture(uTexBack, alignedBackUv);

                            float midF = smoothstep(0.15, 0.95, zNorm);
                            float backF = 1.0 - smoothstep(0.05, 0.85, zNorm);
                            float totalW = midF * midCol.a + backF * backCol.a;
                            vec3 artRgb = totalW > 0.01 ? (midCol.rgb * midF + backCol.rgb * backF) / totalW : vec3(0.86, 0.93, 0.99);
                            // Attenuate slightly inside acrylic slab (0.85x) & fade softly when grazing perpendicular
                            float artPresence = clamp(totalW * 0.78 * (0.35 + 0.65 * (1.0 - ndv * 0.35)), 0.0, 0.78);

                            vec3 glassTint = vec3(0.84, 0.92, 0.98);
                            vec3 baseRgb = mix(glassTint, artRgb * 0.86, artPresence);
                            float specW = pow(max(dot(N, H), 0.0), 40.0) * 0.80;
                            float specW2 = pow(max(dot(N, normalize(L2 + V)), 0.0), 22.0) * 0.35;
                            float litW = (0.48 + 0.36 * ndl + 0.22 * ndl2 + env * 0.30) * expGain;
                            float aW = clamp(0.32 + artPresence * 0.48 + fresnel * 0.34 + (specW + specW2) * 0.25, 0.28, 0.94);
                            vec3 rgbW = clamp(baseRgb * litW * aW + vec3(specW + specW2) * 0.88 + vec3(0.95, 0.98, 1.0) * fresnel * 0.22, 0.0, aW);
                            fragColor = vec4(rgbW, aW);
                        }
                    }
                    else if (uPassMode == 4) {
                        // Subtle crystal-clear front/back surface clearcoat sheen
                        float spec = pow(max(dot(N, H), 0.0), 72.0) * 0.42;
                        float diagGlint = smoothstep(0.76, 0.98, dot(R, normalize(vec3(-0.5, 0.4, 0.76)))) * 0.09;
                        float a = clamp(0.025 + fresnel * 0.20 + spec * 0.30 + diagGlint, 0.0, 0.40);
                        vec3 rgb = clamp(vec3(0.96, 0.985, 1.0) * (fresnel * 0.24 + spec * 0.65 + diagGlint * 1.15) * expGain, 0.0, a);
                        fragColor = vec4(rgb, a);
                    }
                    else if (uPassMode == 3) {
                        // Physics-scaled floating white-print text ghost shadow (crisp at 2mm, soft at 10mm)
                        vec4 t = texture(uTex, vUv);
                        float a = t.a * uGhostAlpha;
                        vec3 rgb = vec3(0.04, 0.06, 0.12) * a;
                        fragColor = vec4(rgb, a);
                    }
                    else {
                        vec4 t = texture(uTex, vUv);
                        if (t.a < 0.015) discard;
                        float shade = (0.86 + 0.18 * ndl + 0.08 * ndl2) * expGain;
                        // Textures are uploaded premultiplied so mipmaps/linear filtering never bleed black/green fringes into thin white lines.
                        vec3 rgb = clamp(t.rgb * shade, 0.0, t.a);
                        fragColor = vec4(rgb, t.a);
                    }
                }
                """;

            string sVert = hdr + """
                layout(location = 0) in vec3 aPos;
                layout(location = 1) in vec3 aNorm;
                layout(location = 2) in vec2 aUv;
                layout(location = 3) in vec2 aArtUv;
                layout(location = 4) in float aSurfType;
                uniform mat4 uMvp;
                out vec2 vUv;
                void main() {
                    vUv = aUv;
                    gl_Position = uMvp * vec4(aPos, 1.0);
                }
                """;

            string sFrag = hdr + """
                in vec2 vUv;
                uniform sampler2D uTex;
                uniform float uAlpha;
                out vec4 fragColor;
                void main() {
                    float a = clamp(texture(uTex, vUv).a * uAlpha, 0.0, 0.55);
                    fragColor = vec4(vec3(0.03, 0.05, 0.09) * a, a);
                }
                """;

            string bVert = hdr + """
                layout(location = 0) in vec2 aPos;
                out vec2 vUv;
                void main() {
                    vUv = aPos * 0.5 + 0.5;
                    gl_Position = vec4(aPos, 0.0, 1.0);
                }
                """;

            string bFrag = hdr + """
                in vec2 vUv;
                uniform sampler2D uTex;
                uniform int uMode;
                uniform float uPad;
                uniform vec2 uDir;
                out vec4 fragColor;
                void main() {
                    if (uMode == 0) {
                        float inner = 1.0 - 2.0 * uPad;
                        vec2 srcUv = (vUv - vec2(uPad)) / inner;
                        if (srcUv.x < 0.0 || srcUv.x > 1.0 || srcUv.y < 0.0 || srcUv.y > 1.0) {
                            fragColor = vec4(0.0);
                            return;
                        }
                        float a = texture(uTex, srcUv).a;
                        fragColor = vec4(0.0, 0.0, 0.0, a);
                    } else {
                        // True 17-tap contiguous separable Gaussian (0.35 sigma spacing -> zero ghosting/grid at any blur radius!)
                        float sum = 0.0;
                        float wSum = 0.0;
                        for (int i = -8; i <= 8; i++) {
                            float t = float(i) * 0.35;
                            float w = exp(-0.5 * t * t);
                            sum += texture(uTex, clamp(vUv + uDir * float(i), vec2(0.0), vec2(1.0))).a * w;
                            wSum += w;
                        }
                        fragColor = vec4(0.0, 0.0, 0.0, sum / wSum);
                    }
                }
                """;

            _program = LinkProgram(gl, vertSrc, fragSrc);
            _uMvp = gl.GetUniformLocationString(_program, "uMvp");
            _uModel = gl.GetUniformLocationString(_program, "uModel");
            _uEye = gl.GetUniformLocationString(_program, "uEye");
            _uLight = gl.GetUniformLocationString(_program, "uLight");
            _uRimLight = gl.GetUniformLocationString(_program, "uRimLight");
            _uTex = gl.GetUniformLocationString(_program, "uTex");
            _uTexBack = gl.GetUniformLocationString(_program, "uTexBack");
            _uPassMode = gl.GetUniformLocationString(_program, "uPassMode");
            _uZOffset = gl.GetUniformLocationString(_program, "uZOffset");
            _uUvOffset = gl.GetUniformLocationString(_program, "uUvOffset");
            _uFlipBackU = gl.GetUniformLocationString(_program, "uFlipBackU");
            _uExposure = gl.GetUniformLocationString(_program, "uExposure");
            _uThickness = gl.GetUniformLocationString(_program, "uThickness");
            _uCardSize = gl.GetUniformLocationString(_program, "uCardSize");
            _uGhostAlpha = gl.GetUniformLocationString(_program, "uGhostAlpha");

            _shadowProg = LinkProgram(gl, sVert, sFrag);
            _sMvp = gl.GetUniformLocationString(_shadowProg, "uMvp");
            _sTex = gl.GetUniformLocationString(_shadowProg, "uTex");
            _sAlpha = gl.GetUniformLocationString(_shadowProg, "uAlpha");

            _shadowBlurProg = LinkProgram(gl, bVert, bFrag);
            _bTex = gl.GetUniformLocationString(_shadowBlurProg, "uTex");
            _bMode = gl.GetUniformLocationString(_shadowBlurProg, "uMode");
            _bPad = gl.GetUniformLocationString(_shadowBlurProg, "uPad");
            _bDir = gl.GetUniformLocationString(_shadowBlurProg, "uDir");

            CreateVao(gl, out _vaoFront, out _vboFront);
            CreateVao(gl, out _vaoBack, out _vboBack);
            CreateVao(gl, out _vaoFrontBev, out _vboFrontBev);
            CreateVao(gl, out _vaoEdges, out _vboEdges);
            CreateQuadVao(gl, out _vaoQuad, out _vboQuad);

            _glReady = true;
            _meshDirty = true;
            _texDirty = true;
        }
        catch
        {
            _glFailed = true;
            FallbackRequired?.Invoke();
        }
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (!_glReady || _glFailed) return;

        if (_meshDirty && _mesh is not null)
        {
            UploadBuffer(gl, _vboFront, _mesh.CapFrontVertices);
            UploadBuffer(gl, _vboBack, _mesh.CapBackVertices);
            UploadBuffer(gl, _vboFrontBev, _mesh.CapFrontBevelVertices);
            UploadBuffer(gl, _vboEdges, _mesh.EdgeVertices);
            _capVertCount = _mesh.CapVertexCount;
            _capBevVertCount = _mesh.CapFrontBevelVertexCount;
            _edgeVertCount = _mesh.EdgeVertexCount;
            _meshDirty = false;
        }
        if (_texDirty && _sandwich is not null)
        {
            UploadTexture(gl, ref _texTop, _sandwich.Top, mipmap: true);
            UploadTexture(gl, ref _texMid, _sandwich.Mid, mipmap: true);
            UploadTexture(gl, ref _texWhiteInk, _sandwich.WhiteInk, mipmap: true);
            UploadTexture(gl, ref _texBack, _sandwich.Back, mipmap: true);
            UploadTexture(gl, ref _texGhost, _sandwich.TextGhost, mipmap: true);
            UploadTexture(gl, ref _texShadow, _sandwich.ShadowMask, mipmap: true);
            _texDirty = false;
            _shadowDirty = true;
        }

        if (_pendingExport is { } exp)
        {
            _pendingExport = null;
            try
            {
                var buf = RenderToOffscreenFbo(gl, exp.Size, exp.ShowShadow);
                exp.Tcs.TrySetResult(buf);
            }
            catch (Exception ex)
            {
                exp.Tcs.TrySetException(ex);
            }
        }

        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        int w = Math.Max(1, (int)Math.Round(Bounds.Width * scale));
        int h = Math.Max(1, (int)Math.Round(Bounds.Height * scale));
        RenderSceneToTarget(gl, fb, w, h, _showBackdropShadow);
    }

    private void RenderSceneToTarget(GlInterface gl, int fb, int w, int h, bool showShadow, float? overrideDistance = null)
    {
        if (_mesh is null || _sandwich is null || _capVertCount == 0)
        {
            gl.BindFramebuffer(GL_FRAMEBUFFER, fb);
            gl.Viewport(0, 0, w, h);
            gl.ClearColor(0f, 0f, 0f, 0f);
            gl.Clear(GlColorBufferBit | GlDepthBufferBit);
            return;
        }

        // Update true 2-pass separable Gaussian backdrop shadow FBO before binding target framebuffer
        if (showShadow && _texShadow != 0)
        {
            float sigmaMm = 0.70f + 0.28f * _backdropDistanceMm;
            UpdateBlurredShadow(gl, sigmaMm);
        }

        gl.BindFramebuffer(GL_FRAMEBUFFER, fb);
        gl.Viewport(0, 0, w, h);
        gl.ClearColor(0f, 0f, 0f, 0f);
        gl.Clear(GlColorBufferBit | GlDepthBufferBit);

        float useDist = overrideDistance ?? _camDistance;
        float cosP = MathF.Cos(_camPitch);
        var target = new Vector3(_panX, _panY, 0f);
        var eye = target + new Vector3(useDist * cosP * MathF.Sin(_camYaw), useDist * MathF.Sin(_camPitch), useDist * cosP * MathF.Cos(_camYaw));
        var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(32f * MathF.PI / 180f, w / (float)h, 1f, 3000f);
        var vp = view * proj;

        float lRad = _lightAngleDeg * MathF.PI / 180f;
        var keyLight = Vector3.Normalize(new Vector3(MathF.Cos(lRad) * 14f, MathF.Sin(lRad) * 14f, 12f));
        var rimLight = Vector3.Normalize(new Vector3(-MathF.Cos(lRad) * 10f, -MathF.Sin(lRad) * 6f, -8f));

        var cards = GetCardInstances();
        float halfZ = _thicknessMm * 0.5f;

        gl.Enable(GlDepthTest);
        gl.Enable(GlBlend);
        _glBlendFunc?.Invoke(GlOne, GlOneMinusSrcAlpha);

        // 1. Cast smooth pre-blurred Gaussian shadow onto backdrop plane behind the acrylic cards
        if (showShadow && _texShadowA != 0)
        {
            float halfW = _mesh.WidthMm * 0.5f;
            float rotClear = MathF.Max(
                MathF.Abs(MathF.Sin(_frontAngleDeg * MathF.PI / 180f)),
                MathF.Abs(MathF.Sin(_backAngleDeg * MathF.PI / 180f))) * halfW;
            float D = halfZ + rotClear + _backdropDistanceMm;
            float shadowZ = -D;
            float tDist = Math.Clamp((_backdropDistanceMm - 1f) / 39f, 0f, 1f);
            float shadowAlpha = 0.37f - tDist * 0.19f;

            float sxOff = -keyLight.X / MathF.Max(0.35f, keyLight.Z) * D * 0.40f;
            float syOff = -keyLight.Y / MathF.Max(0.35f, keyLight.Z) * D * 0.40f;
            float invInner = 1.0f / (1.0f - 2.0f * ShadowPad);

            _glDepthMask?.Invoke(0);
            gl.Disable(GlCullFace); // Allow 180°-rotated back card shadow plane to render!
            gl.UseProgram(_shadowProg);
            gl.ActiveTexture(GlTexture0);
            gl.BindTexture(GlTexture2D, _texShadowA);
            _glUniform1i?.Invoke(_sTex, 0);
            _glUniform1f?.Invoke(_sAlpha, shadowAlpha);
            gl.BindVertexArray(_vaoFront);
            foreach (var c in cards)
            {
                var model = Matrix4x4.CreateScale(invInner, invInner, 1f)
                    * Matrix4x4.CreateRotationY(c.RotRad)
                    * Matrix4x4.CreateTranslation(c.Pos.X + sxOff, c.Pos.Y + syOff, shadowZ - halfZ);
                SetMatrix(gl, _sMvp, model * vp);
                gl.DrawArrays(GlTriangles, 0, _capVertCount);
            }
        }

        // 2. Sort cards far-to-near and draw each physical UV-printed acrylic sandwich!
        cards.Sort((a, b) => Vector3.DistanceSquared(b.Pos, eye).CompareTo(Vector3.DistanceSquared(a.Pos, eye)));

        gl.UseProgram(_program);
        _glUniform3f?.Invoke(_uEye, eye.X, eye.Y, eye.Z);
        _glUniform3f?.Invoke(_uLight, keyLight.X, keyLight.Y, keyLight.Z);
        _glUniform3f?.Invoke(_uRimLight, rimLight.X, rimLight.Y, rimLight.Z);
        _glUniform1f?.Invoke(_uExposure, _exposure);
        _glUniform1f?.Invoke(_uThickness, _thicknessMm);
        _glUniform2f?.Invoke(_uCardSize, _mesh.WidthMm, _mesh.HeightMm);
        _glUniform1i?.Invoke(_uTex, 0);
        _glUniform1i?.Invoke(_uTexBack, 1);

        // Tier B soft studio textGhost offset (0.24 * t) & alpha (2mm -> 0.27, 4mm -> 0.24, 10mm -> 0.15)
        float ghostShiftMm = _thicknessMm * 0.24f;
        float gx = -MathF.Cos(lRad) * ghostShiftMm / Math.Max(1f, _mesh.WidthMm);
        float gy = MathF.Sin(lRad) * ghostShiftMm / Math.Max(1f, _mesh.HeightMm);
        float ghostAlpha = Math.Clamp(0.30f - 0.015f * _thicknessMm, 0.15f, 0.27f);
        _glUniform1f?.Invoke(_uGhostAlpha, ghostAlpha);

        foreach (var c in cards)
        {
            var model = Matrix4x4.CreateRotationY(c.RotRad) * Matrix4x4.CreateTranslation(c.Pos);
            var mvp = model * vp;
            SetMatrix(gl, _uModel, model);
            SetMatrix(gl, _uMvp, mvp);

            Matrix4x4.Invert(model, out var invModel);
            var localEye = Vector3.Transform(eye, invModel);
            bool viewingFront = localEye.Z >= 0f;

            // Glossy beveled acrylic edges + TIR side refraction (binding _texMid on 0, _texBack on 1!)
            gl.Enable(GlCullFace);
            _glCullFace?.Invoke(GlBack);
            _glDepthMask?.Invoke(0);
            _glUniform1i?.Invoke(_uPassMode, 0);
            _glUniform1f?.Invoke(_uZOffset, 0f);
            _glUniform2f?.Invoke(_uUvOffset, 0f, 0f);
            _glUniform1f?.Invoke(_uFlipBackU, _sandwich.BackMirrored ? 1f : 0f);
            gl.ActiveTexture(GlTexture0);
            gl.BindTexture(GlTexture2D, _texMid);
            gl.ActiveTexture(GlTexture1);
            gl.BindTexture(GlTexture2D, _texBack);
            gl.ActiveTexture(GlTexture0);
            gl.BindVertexArray(_vaoEdges);
            gl.DrawArrays(GlTriangles, 0, _edgeVertCount);

            // Inner print sandwich planes: keep backface culling ON (matching Three.js FrontSide/BackSide)
            if (viewingFront)
            {
                DrawCapPass(_vaoBack, _capVertCount, _texBack, 1, -0.18f, 0f, 0f, _sandwich.BackMirrored ? 1f : 0f);
                DrawCapPass(_vaoFront, _capVertCount, _texWhiteInk, 1, -_thicknessMm + 0.12f, 0f, 0f, 0f);
                DrawCapPass(_vaoFront, _capVertCount, _texMid, 1, -_thicknessMm + 0.18f, 0f, 0f, 0f);
                DrawCapPass(_vaoFront, _capVertCount, _texGhost, 3, -_thicknessMm + 0.25f, gx, gy, 0f);
                DrawCapPass(_vaoFront, _capVertCount, _texTop, 2, 0.18f, 0f, 0f, 0f);
                DrawCapPass(_vaoFrontBev, _capBevVertCount, 0, 4, 0.22f, 0f, 0f, 0f);
            }
            else
            {
                DrawCapPass(_vaoFront, _capVertCount, _texTop, 2, 0.18f, 0f, 0f, 0f);
                DrawCapPass(_vaoFront, _capVertCount, _texMid, 1, -_thicknessMm + 0.18f, 0f, 0f, 0f);
                DrawCapPass(_vaoFront, _capVertCount, _texWhiteInk, 1, -_thicknessMm + 0.12f, 0f, 0f, 0f);
                DrawCapPass(_vaoBack, _capVertCount, _texBack, 1, -0.18f, 0f, 0f, _sandwich.BackMirrored ? 1f : 0f);
                DrawCapPass(_vaoBack, _capVertCount, 0, 4, -0.22f, 0f, 0f, 0f);
            }
        }

        _glDepthMask?.Invoke(1);
        gl.BindVertexArray(0);

        void DrawCapPass(int vao, int vertCount, int tex, int passMode, float zOff, float uvX, float uvY, float flipBackU)
        {
            if (passMode is 1 or 2 or 3 && tex == 0) return;
            _glUniform1i?.Invoke(_uPassMode, passMode);
            _glUniform1f?.Invoke(_uZOffset, zOff);
            _glUniform2f?.Invoke(_uUvOffset, uvX, uvY);
            _glUniform1f?.Invoke(_uFlipBackU, flipBackU);
            if (tex != 0)
            {
                gl.ActiveTexture(GlTexture0);
                gl.BindTexture(GlTexture2D, tex);
            }
            gl.BindVertexArray(vao);
            gl.DrawArrays(GlTriangles, 0, vertCount);
        }
    }

    private List<(Vector3 Pos, float RotRad)> GetCardInstances()
    {
        float fRad = _frontAngleDeg * MathF.PI / 180f;
        float bRad = MathF.PI + _backAngleDeg * MathF.PI / 180f;
        var list = new List<(Vector3, float)>(2);
        if (_layoutMode == AcrylicLayoutMode.Front)
            list.Add((Vector3.Zero, fRad));
        else if (_layoutMode == AcrylicLayoutMode.Back)
            list.Add((Vector3.Zero, bRad));
        else
        {
            if (_templateId is "card" or "nameplate")
            {
                list.Add((new Vector3(0f, 30.5f, 0f), fRad));
                list.Add((new Vector3(0f, -30.5f, 0f), bRad));
            }
            else if (_templateId == "floppy")
            {
                list.Add((new Vector3(-52.5f, 0f, 0f), fRad));
                list.Add((new Vector3(52.5f, 0f, 0f), bRad));
            }
            else if (_templateId == "hangtag")
            {
                list.Add((new Vector3(-48.5f, 0f, 0f), fRad));
                list.Add((new Vector3(48.5f, 0f, 0f), bRad));
            }
            else if (_templateId == "badge")
            {
                list.Add((new Vector3(-33.0f, 0f, 0f), fRad));
                list.Add((new Vector3(33.0f, 0f, 0f), bRad));
            }
            else if (_templateId is "pass1" or "pass2" or "endfield" or "elite" or "as25" or "skinpass")
            {
                list.Add((new Vector3(-31.0f, 0f, 0f), fRad));
                list.Add((new Vector3(31.0f, 0f, 0f), bRad));
            }
            else
            {
                list.Add((new Vector3(-27.5f, 0f, 0f), fRad));
                list.Add((new Vector3(27.5f, 0f, 0f), bRad));
            }
        }
        return list;
    }

    private RgbaBuffer RenderToOffscreenFbo(GlInterface gl, int size, bool showShadow)
    {
        int fbo = gl.GenFramebuffer();
        int tex = gl.GenTexture();
        int rbo = 0;
        var rboArr = new int[1];
        var rboH = GCHandle.Alloc(rboArr, GCHandleType.Pinned);
        try
        {
            _glGenRenderbuffers?.Invoke(1, rboH.AddrOfPinnedObject());
            rbo = rboArr[0];

            gl.BindTexture(GlTexture2D, tex);
            gl.TexImage2D(GlTexture2D, 0, GlRgba, size, size, 0, GlRgba, GlUnsignedByte, IntPtr.Zero);
            gl.TexParameteri(GlTexture2D, GlTextureMinFilter, GlLinear);
            gl.TexParameteri(GlTexture2D, GlTextureMagFilter, GlLinear);

            _glBindRenderbuffer?.Invoke(GlRenderbuffer, rbo);
            _glRenderbufferStorage?.Invoke(GlRenderbuffer, GlDepthComponent16, size, size);

            gl.BindFramebuffer(GL_FRAMEBUFFER, fbo);
            gl.FramebufferTexture2D(GL_FRAMEBUFFER, GlColorAttachment0, GlTexture2D, tex, 0);
            _glFramebufferRenderbuffer?.Invoke(GL_FRAMEBUFFER, GlDepthAttachment, GlRenderbuffer, rbo);

            int status = _glCheckFramebufferStatus?.Invoke(GL_FRAMEBUFFER) ?? 0;
            if (status != GlFramebufferComplete)
                throw new InvalidOperationException($"Offscreen FBO incomplete: 0x{status:X}");

            float vpAspect = Bounds.Height > 1 ? (float)(Bounds.Width / Bounds.Height) : 1f;
            float exportDist = vpAspect > 1.02f ? _camDistance * MathF.Min(vpAspect, 1.8f) : _camDistance;
            RenderSceneToTarget(gl, fbo, size, size, showShadow, overrideDistance: exportDist);

            var raw = new byte[size * size * 4];
            var pxH = GCHandle.Alloc(raw, GCHandleType.Pinned);
            try
            {
                _glPixelStorei?.Invoke(GlPackAlignment, 1);
                _glReadPixels?.Invoke(0, 0, size, size, GlRgba, GlUnsignedByte, pxH.AddrOfPinnedObject());
            }
            finally { pxH.Free(); }

            var outPx = new byte[raw.Length];
            int rowBytes = size * 4;
            for (int y = 0; y < size; y++)
            {
                int srcRow = (size - 1 - y) * rowBytes;
                int dstRow = y * rowBytes;
                for (int x = 0; x < rowBytes; x += 4)
                {
                    byte a = raw[srcRow + x + 3];
                    outPx[dstRow + x + 3] = a;
                    if (a == 0) continue;
                    if (a == 255)
                    {
                        outPx[dstRow + x] = raw[srcRow + x];
                        outPx[dstRow + x + 1] = raw[srcRow + x + 1];
                        outPx[dstRow + x + 2] = raw[srcRow + x + 2];
                    }
                    else
                    {
                        outPx[dstRow + x] = (byte)Math.Clamp((raw[srcRow + x] * 255 + (a >> 1)) / a, 0, 255);
                        outPx[dstRow + x + 1] = (byte)Math.Clamp((raw[srcRow + x + 1] * 255 + (a >> 1)) / a, 0, 255);
                        outPx[dstRow + x + 2] = (byte)Math.Clamp((raw[srcRow + x + 2] * 255 + (a >> 1)) / a, 0, 255);
                    }
                }
            }
            return new RgbaBuffer(size, size, outPx);
        }
        finally
        {
            gl.BindFramebuffer(GL_FRAMEBUFFER, 0);
            if (rbo != 0) _glDeleteRenderbuffers?.Invoke(1, rboH.AddrOfPinnedObject());
            rboH.Free();
            gl.DeleteTexture(tex);
            gl.DeleteFramebuffer(fbo);
        }
    }

    private void SetMatrix(GlInterface gl, int loc, Matrix4x4 m)
    {
        var arr = new float[16]
        {
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44
        };
        var h = GCHandle.Alloc(arr, GCHandleType.Pinned);
        try { _glUniformMatrix4fv?.Invoke(loc, 1, 0, h.AddrOfPinnedObject()); }
        finally { h.Free(); }
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        if (_pendingExport is { } pending)
        {
            _pendingExport = null;
            pending.Tcs.TrySetCanceled();
        }
        foreach (var tex in new[] { _texTop, _texMid, _texWhiteInk, _texBack, _texGhost, _texShadow, _texShadowA, _texShadowB })
            if (tex != 0) gl.DeleteTexture(tex);
        _texTop = _texMid = _texWhiteInk = _texBack = _texGhost = _texShadow = _texShadowA = _texShadowB = 0;
        if (_fboShadowA != 0) gl.DeleteFramebuffer(_fboShadowA);
        if (_fboShadowB != 0) gl.DeleteFramebuffer(_fboShadowB);
        _fboShadowA = _fboShadowB = 0;
        _shadowBufW = _shadowBufH = 0;
        foreach (var vbo in new[] { _vboFront, _vboBack, _vboFrontBev, _vboEdges, _vboQuad })
            if (vbo != 0) gl.DeleteBuffer(vbo);
        _vboFront = _vboBack = _vboFrontBev = _vboEdges = _vboQuad = 0;
        foreach (var vao in new[] { _vaoFront, _vaoBack, _vaoFrontBev, _vaoEdges, _vaoQuad })
            if (vao != 0) gl.DeleteVertexArray(vao);
        _vaoFront = _vaoBack = _vaoFrontBev = _vaoEdges = _vaoQuad = 0;
        if (_program != 0) gl.DeleteProgram(_program);
        if (_shadowProg != 0) gl.DeleteProgram(_shadowProg);
        if (_shadowBlurProg != 0) gl.DeleteProgram(_shadowBlurProg);
        _program = _shadowProg = _shadowBlurProg = 0;
        _glReady = false;
    }

    private void UpdateBlurredShadow(GlInterface gl, float sigmaMm)
    {
        if (_mesh is null || _texShadow == 0 || _shadowBlurProg == 0) return;
        float aspect = Math.Max(0.25f, Math.Min(4.0f, _mesh.WidthMm / Math.Max(1f, _mesh.HeightMm)));
        int targetW = aspect >= 1f ? 320 : Math.Max(96, (int)MathF.Round(320 * aspect));
        int targetH = aspect >= 1f ? Math.Max(96, (int)MathF.Round(320 / aspect)) : 320;
        if (!_shadowDirty && _shadowBufW == targetW && _shadowBufH == targetH && MathF.Abs(sigmaMm - _lastShadowSigmaMm) <= 0.04f)
            return;

        if (_shadowBufW != targetW || _shadowBufH != targetH || _fboShadowA == 0 || _fboShadowB == 0)
        {
            if (_fboShadowA != 0) gl.DeleteFramebuffer(_fboShadowA);
            if (_fboShadowB != 0) gl.DeleteFramebuffer(_fboShadowB);
            if (_texShadowA != 0) gl.DeleteTexture(_texShadowA);
            if (_texShadowB != 0) gl.DeleteTexture(_texShadowB);
            CreateShadowTarget(gl, targetW, targetH, out _fboShadowA, out _texShadowA);
            CreateShadowTarget(gl, targetW, targetH, out _fboShadowB, out _texShadowB);
            _shadowBufW = targetW;
            _shadowBufH = targetH;
        }

        float inner = 1.0f - 2.0f * ShadowPad;
        float stepUvX = sigmaMm * inner / Math.Max(1f, _mesh.WidthMm) * 0.35f;
        float stepUvY = sigmaMm * inner / Math.Max(1f, _mesh.HeightMm) * 0.35f;

        gl.Disable(GlDepthTest);
        gl.Disable(GlCullFace);
        gl.Disable(GlBlend);
        gl.Viewport(0, 0, targetW, targetH);
        gl.UseProgram(_shadowBlurProg);
        gl.BindVertexArray(_vaoQuad);
        gl.ActiveTexture(GlTexture0);
        _glUniform1i?.Invoke(_bTex, 0);
        _glUniform1f?.Invoke(_bPad, ShadowPad);

        // Pass 0: Copy sharp shadow mask into padded canvas A
        gl.BindFramebuffer(GL_FRAMEBUFFER, _fboShadowA);
        gl.BindTexture(GlTexture2D, _texShadow);
        _glUniform1i?.Invoke(_bMode, 0);
        gl.DrawArrays(GlTriangles, 0, 6);

        // Pass 1: Horizontal 17-tap Gaussian A -> B
        gl.BindFramebuffer(GL_FRAMEBUFFER, _fboShadowB);
        gl.BindTexture(GlTexture2D, _texShadowA);
        _glUniform1i?.Invoke(_bMode, 1);
        _glUniform2f?.Invoke(_bDir, stepUvX, 0f);
        gl.DrawArrays(GlTriangles, 0, 6);

        // Pass 2: Vertical 17-tap Gaussian B -> A
        gl.BindFramebuffer(GL_FRAMEBUFFER, _fboShadowA);
        gl.BindTexture(GlTexture2D, _texShadowB);
        _glUniform1i?.Invoke(_bMode, 1);
        _glUniform2f?.Invoke(_bDir, 0f, stepUvY);
        gl.DrawArrays(GlTriangles, 0, 6);

        gl.BindVertexArray(0);
        _lastShadowSigmaMm = sigmaMm;
        _shadowDirty = false;
    }

    private static void CreateShadowTarget(GlInterface gl, int w, int h, out int fbo, out int tex)
    {
        fbo = gl.GenFramebuffer();
        tex = gl.GenTexture();
        gl.BindTexture(GlTexture2D, tex);
        gl.TexImage2D(GlTexture2D, 0, GlRgba, w, h, 0, GlRgba, GlUnsignedByte, IntPtr.Zero);
        gl.TexParameteri(GlTexture2D, GlTextureMinFilter, GlLinear);
        gl.TexParameteri(GlTexture2D, GlTextureMagFilter, GlLinear);
        gl.TexParameteri(GlTexture2D, GlTextureWrapS, GlClampToEdge);
        gl.TexParameteri(GlTexture2D, GlTextureWrapT, GlClampToEdge);
        gl.BindFramebuffer(GL_FRAMEBUFFER, fbo);
        gl.FramebufferTexture2D(GL_FRAMEBUFFER, GlColorAttachment0, GlTexture2D, tex, 0);
    }

    private static void CreateQuadVao(GlInterface gl, out int vao, out int vbo)
    {
        float[] verts = [-1f, -1f, 1f, -1f, 1f, 1f, -1f, -1f, 1f, 1f, -1f, 1f];
        vao = gl.GenVertexArray();
        vbo = gl.GenBuffer();
        gl.BindVertexArray(vao);
        gl.BindBuffer(GlArrayBuffer, vbo);
        var h = GCHandle.Alloc(verts, GCHandleType.Pinned);
        try { gl.BufferData(GlArrayBuffer, new IntPtr(verts.Length * sizeof(float)), h.AddrOfPinnedObject(), GlStaticDraw); }
        finally { h.Free(); }
        gl.VertexAttribPointer(0, 2, GlFloat, 0, 2 * sizeof(float), IntPtr.Zero);
        gl.EnableVertexAttribArray(0);
        gl.BindVertexArray(0);
    }

    private static void CreateVao(GlInterface gl, out int vao, out int vbo)
    {
        vao = gl.GenVertexArray();
        vbo = gl.GenBuffer();
        gl.BindVertexArray(vao);
        gl.BindBuffer(GlArrayBuffer, vbo);
        int stride = ContourMeshBuilder.FloatsPerVertex * sizeof(float);
        gl.VertexAttribPointer(0, 3, GlFloat, 0, stride, IntPtr.Zero);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(1, 3, GlFloat, 0, stride, new IntPtr(3 * sizeof(float)));
        gl.EnableVertexAttribArray(1);
        gl.VertexAttribPointer(2, 2, GlFloat, 0, stride, new IntPtr(6 * sizeof(float)));
        gl.EnableVertexAttribArray(2);
        gl.VertexAttribPointer(3, 2, GlFloat, 0, stride, new IntPtr(8 * sizeof(float)));
        gl.EnableVertexAttribArray(3);
        gl.VertexAttribPointer(4, 1, GlFloat, 0, stride, new IntPtr(10 * sizeof(float)));
        gl.EnableVertexAttribArray(4);
        gl.BindVertexArray(0);
    }

    private static void UploadBuffer(GlInterface gl, int vbo, float[] data)
    {
        if (data.Length == 0) return;
        var h = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            gl.BindBuffer(GlArrayBuffer, vbo);
            gl.BufferData(GlArrayBuffer, new IntPtr(data.Length * sizeof(float)), h.AddrOfPinnedObject(), GlStaticDraw);
        }
        finally { h.Free(); }
    }

    private void UploadTexture(GlInterface gl, ref int tex, RgbaBuffer buf, bool mipmap)
    {
        if (tex == 0) tex = gl.GenTexture();
        gl.BindTexture(GlTexture2D, tex);
        _glPixelStorei?.Invoke(GlUnpackAlignment, 1);
        // Premultiply RGB by alpha before uploading so OpenGL mipmap/linear filtering never bleeds transparent black or neighbor hues across thin strokes.
        var src = buf.Pixels;
        var premul = new byte[src.Length];
        for (int i = 0; i < src.Length; i += 4)
        {
            byte a = src[i + 3];
            premul[i + 3] = a;
            if (a == 255)
            {
                premul[i] = src[i];
                premul[i + 1] = src[i + 1];
                premul[i + 2] = src[i + 2];
            }
            else if (a > 0)
            {
                premul[i] = (byte)((src[i] * a + 127) / 255);
                premul[i + 1] = (byte)((src[i + 1] * a + 127) / 255);
                premul[i + 2] = (byte)((src[i + 2] * a + 127) / 255);
            }
        }
        var h = GCHandle.Alloc(premul, GCHandleType.Pinned);
        try
        {
            gl.TexImage2D(GlTexture2D, 0, GlRgba, buf.Width, buf.Height, 0, GlRgba, GlUnsignedByte, h.AddrOfPinnedObject());
        }
        finally { h.Free(); }
        gl.TexParameteri(GlTexture2D, GlTextureWrapS, GlClampToEdge);
        gl.TexParameteri(GlTexture2D, GlTextureWrapT, GlClampToEdge);
        gl.TexParameteri(GlTexture2D, GlTextureMagFilter, GlLinear);
        if (mipmap && _glGenerateMipmap is not null)
        {
            _glGenerateMipmap(GlTexture2D);
            gl.TexParameteri(GlTexture2D, GlTextureMinFilter, GlLinearMipmapLinear);
        }
        else
        {
            gl.TexParameteri(GlTexture2D, GlTextureMinFilter, GlLinear);
        }
    }

    private static int LinkProgram(GlInterface gl, string vertSrc, string fragSrc)
    {
        int vs = CompileShader(gl, GlVertexShader, vertSrc);
        int fs;
        try
        {
            fs = CompileShader(gl, GlFragmentShader, fragSrc);
        }
        catch
        {
            gl.DeleteShader(vs);
            throw;
        }
        int prog = gl.CreateProgram();
        gl.AttachShader(prog, vs);
        gl.AttachShader(prog, fs);
        gl.LinkProgram(prog);
        gl.DeleteShader(vs);
        gl.DeleteShader(fs);
        var getProgramiv = BindProc<GlGetProgramivDel>(gl, "glGetProgramiv");
        if (getProgramiv is not null)
        {
            var linked = new int[1];
            var h = GCHandle.Alloc(linked, GCHandleType.Pinned);
            try { getProgramiv(prog, GlLinkStatus, h.AddrOfPinnedObject()); }
            finally { h.Free(); }
            if (linked[0] == 0)
            {
                gl.DeleteProgram(prog);
                throw new InvalidOperationException("GLSL program link failed.");
            }
        }
        return prog;
    }

    private static int CompileShader(GlInterface gl, int type, string src)
    {
        int sh = gl.CreateShader(type);
        string? err = gl.CompileShaderAndGetError(sh, src);
        if (!string.IsNullOrEmpty(err))
        {
            gl.DeleteShader(sh);
            throw new InvalidOperationException($"GLSL compile failed: {err}");
        }
        return sh;
    }

    private static T? BindProc<T>(GlInterface gl, string name) where T : Delegate
    {
        IntPtr ptr = gl.GetProcAddress(name);
        return ptr != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<T>(ptr) : null;
    }
}
