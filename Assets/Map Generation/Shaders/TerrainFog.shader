// Fog of war overlay (#24): drawn over the terrain mesh as its second material, in the transparent queue. It covers unexplored
// tiles (and revealing ones ahead of the front, #47) with a dark drifting haze, and draws the reveal front's cyan line.
// It runs after ambient occlusion (#46), which in forward rendering shades every opaque pixel by depth and would otherwise
// show the hidden terrain's shape through the fog. Premultiplied: rgb = fog colour x fog + glow, alpha = fog.
Shader "Custom/TerrainFog" {
	SubShader {
		Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
		ZWrite Off
		ZTest LEqual
		Blend One OneMinusSrcAlpha
		Offset -1, -1

		Pass {
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma target 3.5
			#include "UnityCG.cginc"
			#include "TerrainCommon.cginc"

			struct v2f {
				float4 pos : SV_POSITION;
				float3 worldPos : TEXCOORD0;
				float2 layoutCoordinate : TEXCOORD1;
				float localHeight : TEXCOORD2;
			};

			v2f vert(appdata_base v) {
				v2f o;
				o.pos = UnityObjectToClipPos(v.vertex);
				o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
				o.layoutCoordinate = LayoutCoordinateOf(v.vertex);
				o.localHeight = v.vertex.y;
				return o;
			}

			float4 frag(v2f IN) : SV_Target {
				float weights[9];
				int indices[9];
				int layoutIndices[9];
				float totalWeight;
				TileWeights(IN.layoutCoordinate, IN.localHeight, weights, indices, layoutIndices, totalWeight);

				// Same tiles and weights as the terrain's blend, so the fog edge sits exactly where the terrain fades out
				float noise = -1;
				float fog = 0;
				float usedWeight = 0;

				[unroll]
				for (int j = 0; j < 9; j++) {
					float weight = weights[j] / max(totalWeight, 1e-5);
					if ((weight > minimumWeight || j == 4) && indices[j] >= 0) {
						fog += weight * (1 - TileShown(IN.worldPos, layoutIndices[j], indices[j], noise));
						usedWeight += weight;
					}
				}
				fog = saturate(fog / max(usedWeight, 1e-5));

				float3 glow = RevealGlow(IN.layoutCoordinate, IN.worldPos, noise);
				if (fog <= 0 && all(glow <= 0)) {
					discard;
				}

				return float4(FogColour(IN.worldPos) * fog + glow, fog);
			}
			ENDCG
		}
	}
}
