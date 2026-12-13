Shader "Hidden/Sakura/BackdropComposite"
{
    Properties { _MainTex("Avatar", 2D) = "black" {} _Background("Background", Color) = (0,1,0,1) _Media("Background media", 2D) = "black" {} _UseMedia("Use media", Float) = 0 _MediaScale("Media crop", Vector) = (1,1,0,0)
        _MainTexScale("Avatar crop", Vector) = (1,1,0,0)
        _RecordingFrame("Prepare recording frame", Float) = 0 _FlipRecordingY("Flip recording frame", Float) = 0 }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            ZTest Always ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            sampler2D _Media;
            float4 _Background;
            float _UseMedia;
            float4 _MediaScale;
            float4 _MainTexScale;
            float _RecordingFrame;
            float _FlipRecordingY;
            float4 frag(v2f_img input) : SV_Target
            {
                float2 uv = input.uv;
                uv.y = lerp(uv.y, 1 - uv.y, _FlipRecordingY);
                float4 avatar = tex2D(_MainTex, (uv - .5) * _MainTexScale.xy + .5);
                float4 media = tex2D(_Media, (uv - .5) * _MediaScale.xy + .5) * _UseMedia;
                float4 background = float4(media.rgb * media.a + _Background.rgb * _Background.a * (1 - media.a), media.a + _Background.a * (1 - media.a));
                float4 output = float4(avatar.rgb + background.rgb * (1 - avatar.a), avatar.a + background.a * (1 - avatar.a));
                if (_RecordingFrame > 0.5)
                    output.rgb = output.a < .5 / 255 ? 0 : saturate(output.rgb / output.a);
                return output;
            }
            ENDHLSL
        }
    }
}
