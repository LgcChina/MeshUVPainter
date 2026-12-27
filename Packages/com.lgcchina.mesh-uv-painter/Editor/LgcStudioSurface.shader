Shader "Hidden/LGC/MeshUVPainter/Surface"
{
    Properties
    {
        _MainTex ("Canvas", 2D) = "white" {}
        _Guide ("Projection", 2D) = "black" {}
        _Allowed ("Editable UV", 2D) = "white" {}
        _FillMask ("UV fill preview", 2D) = "black" {}
    }
    SubShader
    {
        Pass
        {
            Cull Back ZWrite On ZTest LEqual
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #pragma target 3.0
            sampler2D _MainTex, _Guide, _Allowed, _FillMask;
            float _FillActive, _Checkers;
            float _Opacity, _Twin, _Wrap;
            float4 _Mapping, _WireColor, _ClearPaint;
            float4x4 _Primary, _Secondary;
            struct Varyings {
                float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 n : TEXCOORD1;
                float3 a : TEXCOORD2; float3 b : TEXCOORD3; float2 bary : TEXCOORD4;
            };
            Varyings vert(appdata_full v)
            {
                Varyings o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy; o.bary = v.texcoord2.xy;
                o.n = mul((float3x3)UNITY_MATRIX_IT_MV, v.normal);
                o.a = _Wrap > 0 ? float3(v.texcoord1.xy,1)*v.texcoord3.x : mul(_Primary,v.vertex).xyz;
                o.b = _Wrap > 0 ? float3(v.texcoord1.zw,1)*v.texcoord3.y : mul(_Secondary,v.vertex).xyz;
                return o;
            }
            float4 guide(float3 coord, float mirror)
            {
                float2 q = coord.xy / max(coord.z,.000001);
                q.x *= mirror;
                float2 st = float2(q.x*_Mapping.x-q.y*_Mapping.y,q.x*_Mapping.y+q.y*_Mapping.x)*_Mapping.zw+.5;
                float4 c = tex2D(_Guide,st);
                c.a *= (coord.z>0 && all(st>=0) && all(st<=1)) ? 1 : 0;
                return c;
            }
            float4 frag(Varyings i) : SV_Target
            {
                float4 paint = tex2D(_MainTex, i.uv);
                float3 n = normalize(i.n);
                float key = saturate(dot(n, float3(-.32,.46,.83)));
                float3 bg = _ClearPaint.rgb;
                if (_Checkers>0)
                {
                    float2 tile=floor(i.pos.xy/16);
                    bg=lerp(.075,.145,fmod(tile.x+tile.y,2));
                }
                float3 base = lerp(bg, paint.rgb, paint.a);
                if (_Opacity>0)
                {
                    float4 top=guide(i.a,1);
                    if (_Twin>0 && top.a==0) top=guide(i.b,-1);
                    base=lerp(base,top.rgb,top.a*_Opacity*tex2D(_Allowed,i.uv).a);
                }
                base *= .69 + .36 * key;
                if (_FillActive>0 && all(i.uv>=0) && all(i.uv<=1))
                    base=lerp(base,float3(.29,.86,1),.48*tex2D(_FillMask,i.uv).a);
                if (_WireColor.a>0)
                {
                    float3 edges=float3(i.bary,1-i.bary.x-i.bary.y);
                    float3 pixels=edges/max(fwidth(edges),.0000001);
                    float coverage=1-smoothstep(.12,.95,min(pixels.x,min(pixels.y,pixels.z)));
                    base=lerp(base,_WireColor.rgb,_WireColor.a*coverage);
                }
                return float4(base,1);
            }
            ENDCG
        }
    }
}
