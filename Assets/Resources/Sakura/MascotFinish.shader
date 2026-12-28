/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 */


Shader "Sakura/MascotFinish"
{
    Properties
    {
        [PerRendererData] _MainTex ("Texture", 2D) = "white" {}
        [PerRendererData] cubism_ModelOpacity("Model Opacity", Float) = 1

        _Sheet ("Master face", 2D) = "white" {}
        _Portrait ("Starter portrait", 2D) = "black" {}
        _Sclera ("Sclera mask", 2D) = "white" {}
        _Finish ("Mascot finish", Float) = 0
        // Extension Color settings.
        [PerRendererData] cubism_MultiplyColor("Multiply Color", Color) = (1.0, 1.0, 1.0, 1.0)
        [PerRendererData] cubism_ScreenColor("Screen Color", Color) = (0.0, 0.0, 0.0, 1.0)

        // Transform settings.
        [PerRendererData] _OffsetScale ("OffsetScale", Vector) = (0, 0, 1, 1)
        [PerRendererData] _ZOffset ("Z Offset", Float) = 0
        [PerRendererData] _RotationQuaternion ("Rotation Quaternion", Vector) = (0, 0, 0, 1)

        // Blend settings.
        _SrcColor("Source Color", Int) = 1
        _DstColor("Destination Color", Int) = 10
        _SrcAlpha("Source Alpha", Int) = 1
        _DstAlpha("Destination Alpha", Int) = 10

        // Culling setting.
        _Cull("Culling", Int) = 0

        [Toggle(CUBISM_MASK_ON)] cubism_MaskOn("Mask?", Int) = 0
        [Toggle(CUBISM_INVERT_ON)] cubism_InvertOn("Inverted?", Int) = 0

        [PerRendererData] cubism_MaskTexture("cubism_Internal", 2D) = "white" {}
        [PerRendererData] cubism_MaskTile("cubism_Internal", Vector) = (0, 0, 0, 0)
        [PerRendererData] cubism_MaskTransform("cubism_Internal", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Blend    [_SrcColor][_DstColor], [_SrcAlpha][_DstAlpha]

        Tags {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
            "RenderPipeline" = "UniversalPipeline"
        }

        Cull     [_Cull]
        Lighting Off
        ZWrite   Off
        ZTest LEqual

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ CUBISM_INVERT_ON
            #pragma multi_compile _ CUBISM_MASK_ON

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Assets/Live2D/Cubism/Rendering/Resources/Live2D/Cubism/Shaders/CubismCG.cginc"

            struct Attributes
            {
                float4 vertex : POSITION;
                float4 color    : COLOR;
                float2 texcoord : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float2 texcoord : TEXCOORD0;
                float4 color    : COLOR;
                float4 vertex : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO

                // Add Cubism specific vertex output data.
                float2 eyeUV : TEXCOORD1;
                CUBISM_VERTEX_OUTPUT
            };

            CUBISM_MATERIAL_TEXTURES_BEGIN
            sampler2D _MainTex;
            sampler2D _Sclera;
            sampler2D _Portrait;
            sampler2D _Sheet;

            // Include Cubism specific shader textures.
            CUBISM_SHADER_TEXTURES

            CUBISM_MATERIAL_VARIABLES_BEGIN
            float4 _MainTex_ST;
            float _Finish, _Mirror, _Hinge, _Join, _Wave;
            float4 _Portrait_TexelSize;
            float4 _Tile, _EyeU, _EyeV, _WhiteRect;
            float4 _LensOrigin, _LensBasis, _LensRect, _AnchorDelta;
            float4 _MainTex_TexelSize;
            half4 cubism_MultiplyColor;
            half4 cubism_ScreenColor;
            float4 _OffsetScale;
            float4 _RotationQuaternion;
            float _ZOffset;

            #if defined(CUBISM_MASK_ON) || defined(CUBISM_INVERT_ON)
            int cubism_InvertOn;
            #endif

            // Include Cubism specific shader uniforms.
            CUBISM_SHADER_UNIFORMS

            CBUFFER_END

            #include "MasterPortrait.hlsl"

            // Quaternion rotation function.
            float3 quaternion(float4 quat, float3 vec)
            {
                // Normalize quaternion to ensure unit length
                float4 normalizedQuat = normalize(quat);
                float3 qv = normalizedQuat.xyz;
                float qw = normalizedQuat.w;

                // Calculate cross product once.
                float3 crossVec = cross(qv, vec);

                return vec + 2.0 * (qw * crossVec + cross(qv, crossVec));
            }

            Varyings vert (Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                // Convert vertex position
                float4 vertex = IN.vertex;
                vertex.xy += _AnchorDelta.xy;
                if (_Finish == 13)
                {
                    // Taper the lower cheeks while retaining the native head-turn deformation.
                    float2 q = (IN.texcoord-float2(.0311,.01834))/float2(.78389,.96093);
                    vertex.x -= (q.x-.5)*.009*(1-smoothstep(.19,.51,q.y));
                    vertex.y += .0025*(1-smoothstep(.02,.18,q.y));
                }
                if (_Join == 2 || _Join == 3)
                    vertex.y -= .002*(1-smoothstep(_Tile.y,lerp(_Tile.y,_Tile.w,.15),IN.texcoord.y));
                if (_Finish == 15) vertex.y -= .004;
                if (_Finish == 5) vertex.y += .002;
                if (_Finish == 16) vertex.y -= .001;
                if (_Finish == 4 && _Tile.y > .65) vertex.y -= .0012;
                if (_Finish == 12 && _LensOrigin.z > 0)
                {
                    float2 local = (IN.texcoord-_LensRect.xy)*_LensRect.zw-.5;
                    vertex.xy = _LensOrigin.xy + _LensBasis.xy*local.x + _LensBasis.zw*local.y;
                }
                OUT.eyeUV = float2(dot(_EyeU.xyz,float3(vertex.xy,1)),dot(_EyeV.xyz,float3(vertex.xy,1)));
                if (_Master > .5)
                {
                    float2 local = (IN.texcoord - float2(.0311,.01834))/float2(.78389,.96093);
                    float2 master = float2(687,896) + (local-.5)*float2(1250,-1130);
                    vertex.xy = masterPosition(master);
                    OUT.eyeUV=master;
                }
                vertex.xy *= _OffsetScale.zw;  // Scale

                // Apply quaternion rotation (3-axis rotation)
                float3 rotatedPos = quaternion(_RotationQuaternion, vertex.xyz);
                vertex.xyz = rotatedPos;

                vertex.xy += _OffsetScale.xy;  // Offset
                vertex.z += _ZOffset; // Z Offset

                // Setting vertex position.
                OUT.vertex = TransformObjectToHClip(vertex.xyz);

                OUT.texcoord = IN.texcoord;
                OUT.color = IN.color;

                // Initialize Cubism specific vertex output data.
                CUBISM_INITIALIZE_VERTEX_OUTPUT(IN, OUT);

                return OUT;
            }

            half4 frag (Varyings IN) : SV_Target
            {
                if (_Covered > .5) discard;
                if (_Master > .5) return masterArt(IN.eyeUV) * IN.color.a * cubism_ModelOpacity;
                // Sample the texture
                float2 uv = IN.texcoord;
                float2 texel = abs(_MainTex_TexelSize.xy);
                // Keep the filter footprint on this cut, especially at the crown joins.
                if (_Tile.z > _Tile.x)
                    uv = clamp(uv, _Tile.xy+1.6*texel, _Tile.zw-1.6*texel);
                half4 textureColor = tex2D(_MainTex, uv);

                // Preserve straight coverage until the single CUBISM_APPLY_ALPHA below.
                float2 h = _MainTex_TexelSize.xy * .85;
                half4 l = tex2D(_MainTex, uv - float2(h.x,0));
                half4 r = tex2D(_MainTex, uv + float2(h.x,0));
                half4 t = tex2D(_MainTex, uv + float2(0,h.y));
                half4 b = tex2D(_MainTex, uv - float2(0,h.y));
                half support = l.a + r.a + t.a + b.a;
                half3 avg = (l.rgb*l.a + r.rgb*r.a + t.rgb*t.a + b.rgb*b.a) / max(.001h,support);
                half a = textureColor.a;
                half3 c = lerp(textureColor.rgb, avg, saturate(support*.5h)*(1-a)*.64h);
                half3 detail = clamp(c-avg,-.09h,.09h)*smoothstep(.4h,.98h,a)*saturate(support*.35h);
                half lum = dot(c,half3(.25,.65,.10));
                half light = smoothstep(.27h,.86h,lum);
                half rim = saturate((b.a-t.a)*.7h + (r.a-l.a)*.3h)*a;
                if (_Finish == 1) c = c*(.77h+.38h*light)+detail*.55h+half3(.029,.012,.002)*light;
                else if (_Finish == 2) c *= .68h;
                else if (_Finish == 3) c = c*1.16h + .045h*light;
                else if (_Finish == 4) c = c*.72h + detail*.58h;
                else if (_Finish == 5) c = c*half3(1.13,.79,.84)+detail*.45h+half3(.08,.045,.04)*light;
                else if (_Finish == 6 || _Finish == 12)
                {
                    // Keep the glass clear and shift only the opaque wire to gold.
                    half3 gold = lerp(half3(.047,.015,.006),half3(.84,.488,.082),pow(saturate(lum),.84));
                    c = lerp(c,gold+half3(.22,.28,.48)*light,smoothstep(.2h,.83h,a)*.85h)+detail*.48h;
                }
                else if (_Finish == 7) c = c*half3(1.10,.97,1.01)+detail*.52h;
                else if (_Finish == 8)
                {
                    half red = smoothstep(.045h,.38h,c.r-max(c.g,c.b));
                    c = c*(.78h+.33h*light)+detail*.43h;
                    c.r += red*.095h*c.r;
                    c += half3(.066,.029,.017)*rim*smoothstep(.045h,.36h,lum);
                }
                else if (_Finish == 9) c = c*(.94h+.11h*light)+detail*.32h+half3(.085,.057,.054)*rim*light;
                else if (_Finish == 11)
                {
                    // Shared coordinates across the three horizontal strips, for both mouth shapes.
                    float2 q = (float2(uv.x,1-uv.y)*1024-float2(750,800))/float2(117,161);
                    float x = abs(q.x);
                    float upper = .083*x*x-.013;
                    float bottom = 1.01-.95*pow(saturate(x),1.78);
                    float edge = min(q.y-upper,bottom-q.y);
                    float aa = max(fwidth(edge)*.65,.003);
                    textureColor.a *= smoothstep(-aa,aa,edge);
                    c *= lerp(.71,1.02,smoothstep(.0,.06,edge));
                    c += half3(.13,.058,.05)*smoothstep(.44,.82,q.y)*light;
                }
                if (_Finish == 12)
                {
                    // Independent, lens-local specular layer. Composite in straight colour.
                    float2 p = (uv-_LensRect.xy)*_LensRect.zw-.5;
                    float band = p.x + .62*p.y + .29;
                    float inside = 1-smoothstep(.39,.44,length(p));
                    float shine = inside*(.032*(1-smoothstep(.038,.062,abs(band)))
                                        + .014*(1-smoothstep(.006,.016,abs(band-.09))));
                    textureColor.a = a+(1-a)*shine;
                    c = lerp(c,half3(1,.968,.93),shine*(1-a)/max(.0001,textureColor.a));
                }
                if (_Finish == 9 || _Finish == 7)
                    textureColor.a = smoothstep(.008,.09,a)*lerp(a,1,smoothstep(.91,.98,a));
                if (_Join == 1 || _Join == 4)
                    textureColor.a *= smoothstep(0,.0025,(_Tile.w-IN.texcoord.y)/(_Tile.w-_Tile.y)*.145);
                if (_Hinge != 0)
                {
                    float2 q = (IN.texcoord-_Tile.xy)/(_Tile.zw-_Tile.xy);
                    if (_Hinge < 0) q.x=1-q.x;
                    float tab = length(max(abs(float2((q.x-.80)*.79,(q.y-.534)*3.1))-float2(.127,.071),0));
                    float tabAlpha = 1-smoothstep(.064,.089,tab);
                    half3 brass = lerp(half3(.1,.028,.007),half3(.82,.42,.082),1-smoothstep(.02,.055,tab));
                    brass += half3(.22,.23,.15)*(1-smoothstep(0,.017,abs(q.y-.55)));
                    c = lerp(c,brass,tabAlpha);
                    textureColor.a=max(a,tabAlpha);
                }
                if (_Finish == 4)
                {
                    // Suppress the low-opacity rectangular matte on the lower eyelid.
                    textureColor.a *= smoothstep(.08,.48,a);
                    c *= .81h;
                }
                if (_Finish == 5)
                {
                    float2 p = (float2(uv.x,1-uv.y)*1024-float2(280,894))/float2(12,3.5);
                    float2 lip = (float2(uv.x,1-uv.y)*1024-float2(271,881))/float2(117,30);
                    c = lerp(c,half3(.93,.228,.227),.29*saturate(1-length(lip))*smoothstep(.15,.48,lum));
                    c += half3(.36,.32,.31)*(1-smoothstep(.32,1,length(p)));
                }
                if (_Finish == 1 && _Portrait_TexelSize.z > 64)
                {
                    float2 q = (IN.texcoord-_Tile.xy)/(_Tile.zw-_Tile.xy);
                    float2 irisUV = float2(.490,.494)+(q-.5)*float2(.93,.935);
                    half4 iris = tex2D(_Portrait,irisUV);
                    c = iris.rgb;
                    textureColor.a = smoothstep(.045,.94,iris.a);
                }
                if (_Finish == 13 && _Portrait_TexelSize.z > 64)
                {
                    float2 q = (IN.texcoord-float2(.0311,.01834))/float2(.78389,.96093);
                    half4 skin = tex2D(_Portrait,float2(.5,.494)+(q-.5)*float2(.932,.984));
                    c = skin.rgb;
                    textureColor.a = smoothstep(.055,.85,skin.a);
                }
                if (_Finish == 14)
                {
                    // Remove the old baked skin rectangle, keeping fine lash ink.
                    float2 q = (IN.texcoord-_Tile.xy)/(_Tile.zw-_Tile.xy);
                    if (_Mirror > .5) q.x=1-q.x;
                    float lashY = .372 + 1.36*(q.x-.38)*(q.x-.38);
                    float stroke = (1-smoothstep(.01,.035,abs(q.y-lashY)))*
                        smoothstep(.06,.25,q.x)*(1-smoothstep(.67,.8,q.x));
                    float flick = 0;
                    [unroll] for (int i=0;i<3;i++)
                    {
                        float x = .56+.056*i;
                        float y = .372+1.36*(x-.38)*(x-.38)-q.y;
                        flick=max(flick,(1-smoothstep(.001,.008,abs(q.x-x-y*.24)))*smoothstep(-.02,.02,y)*(1-smoothstep(.04,.14,y)));
                    }
                    textureColor.a = max(stroke*.8,flick*.83);
                    c = half3(.16,.039,.036);

                }
                if (_Finish == 15) c *= half3(.81,.62,.55);
                if (_Finish == 16) c *= half3(1.05,.82,.78);
                if (_Wave>.5) textureColor.a *= smoothstep(.155,.23,(_Tile.w-IN.texcoord.y)/(_Tile.w-_Tile.y));
                textureColor.rgb = saturate(c);

                // Multiply
                textureColor.rgb *= cubism_MultiplyColor.rgb;
                // Screen
                textureColor.rgb = (textureColor.rgb + cubism_ScreenColor.rgb) - (textureColor.rgb * cubism_ScreenColor.rgb);

                half4 OUT = textureColor * IN.color;

                // Apply Cubism mask and alpha.
                if (_Finish <= 3 && _WhiteRect.z != 0)
                {
                    float2 p = IN.eyeUV;
                    float2 w = _WhiteRect.xy + saturate(p)*_WhiteRect.zw;
                    half coverage = tex2D(_Sclera,w).a;
                    half inside = step(0,min(min(p.x,p.y),min(1-p.x,1-p.y)));
                    OUT.a *= coverage*inside;
                    OUT.rgb *= OUT.a;
                    OUT *= cubism_ModelOpacity;
                }
                else
                {
                    CUBISM_APPLY_ALPHA(IN, OUT);
                }

                return OUT;
            }
            ENDHLSL
        }
    }
}
