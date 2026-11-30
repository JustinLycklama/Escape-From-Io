// Terrain shader for every MapContainer (created in MapsManager). Blends each layout tile's texture into its neighbours.
//
// #26: every pixel takes a weighted blend of the 3x3 layout tiles around it. A tile's weight falls off exponentially with the
// distance (in tile units) from the pixel to that tile's square, so the blend is continuous across edges and rounds off at
// corners, with no special cases. Higher-priority regions (mountain > land > water) get a weight boost, which pushes their
// texture a little past the tile edge and over the cliff quad between the two. Albedo and bump blend with the same weights.
//
// #38 tile ownership: the point's own tile always shows its texture (no height mask on it), neighbours only fade in within a
// narrow band at the boundary, and selection / action tints apply to the owning tile only.
//
// #47 reveal / #24 fog of war: a tile being revealed (Unknown -> its real type) stays fog until a noisy front, spreading from
// where sight opened, passes over it. The fog and the front's cyan line are drawn by the TerrainFog overlay (the container's
// second material); this shader draws only the terrain, blended from the tiles that are shown. TerrainCommon.cginc holds
// what both share.

Shader "Custom/TerrainSelectionMobile" {
	Properties{
		_MainTex("Base (RGB)", 2D) = "white" {}
		[NoScaleOffset] _BumpMap("Normalmap", 2D) = "bump" {}
		_SpecColor("Specular colour (water highlight, #45)", Color) = (1, 0.97, 0.9, 1)
	}

	SubShader{
		Tags { "RenderType" = "Opaque" }
		LOD 250

		CGPROGRAM
		// BlinnPhong (#45): with Gloss 0 it lights exactly like Lambert, so only water (Gloss > 0) gets a highlight
		#pragma surface surf BlinnPhong noforwardadd vertex:vert
		// 3.5 for texture arrays. Note UnpackScaleNormal only applies its scale at target >= 3.0; the old shader passed 1000
		// at the default target, where it was ignored, so the bump strength here is 1 to keep the same look.
		#pragma target 3.5

		#include "TerrainCommon.cginc"

		UNITY_DECLARE_TEX2DARRAY(baseTextures);
		UNITY_DECLARE_TEX2DARRAY(bumpMapTextures);
		float indexScale[20];

		// Max width / height per map is 10x10
		float actionAtIndex[10*10];

		float2 selection;

		// Used as a bool. 0 is skip selection calculations
		float hasSelection;

		// Tile grid lines (#34), set by MapContainer.SetupMaterialShader. rgb = colour, a = strength (0 = off). Width in screen pixels.
		float4 gridLineColor;
		float gridLineWidth;

		static const float tintEdge = 0.04;          // selection / action tints fade in over this distance inside their tile (#38)

		// Water look (#45): a sun highlight on a slowly scrolling ripple. Water texture index from MapContainer.SetupMaterialShader.
		float waterTextureIndex;
		static const float waterShininess = 0.1;    // o.Specular (exponent = 128 x this): lower is a broader sheen
		static const float waterGloss = 0.8;         // highlight strength
		static const float rippleSpeed = 6.0;        // world units per second each ripple layer scrolls
		static const float rippleStrength = 1.0;     // how much of the scrolled ripple replaces the still bump

		struct Input
		{
			// Pre-Defined
			float3 worldPos;
			float3 worldNormal; INTERNAL_DATA

			// Custom
			float2 layoutCoordinate;
			float localHeight;   // mesh-local y = normalized terrain height

			// World-space tangent frame, built the same way Unity's surface shader does, so surf can convert
			// its world-space bump normal into the tangent space o.Normal expects (#27)
			float3 frameTangent;
			float3 frameBinormal;
			float3 frameNormal;
		};

		void vert(inout appdata_full v, out Input o) {
			UNITY_INITIALIZE_OUTPUT(Input, o);

			o.frameNormal = UnityObjectToWorldNormal(v.normal);
			o.frameTangent = UnityObjectToWorldDir(v.tangent.xyz);
			o.frameBinormal = cross(o.frameNormal, o.frameTangent) * v.tangent.w * unity_WorldTransformParams.w;

			o.layoutCoordinate = LayoutCoordinateOf(v.vertex);
			o.localHeight = v.vertex.y;
		}

		/* Surface Helpers */

		// Texture array samples take explicit gradients (#40 phase 4). The samples sit inside per-pixel branches (which tiles have
		// weight, which tile is the centre), and implicit derivatives are undefined there: where a 2x2 pixel quad straddled a tile
		// boundary the GPU picked a wrong mip, drawing a thin dashed line along every boundary. dpdx / dpdy are ddx / ddy of the
		// world position, taken once in surf outside any branch. PC / DX11 only, like the rest of the project.
		// The surface shader analysis pass declares arrays as sampler2DArray (no methods), so it gets the plain sample.
		#if defined(SHADER_TARGET_SURFACE_ANALYSIS)
			#define SAMPLE_ARRAY_GRAD(tex, coord, dx, dy) UNITY_SAMPLE_TEX2DARRAY(tex, coord)
		#else
			#define SAMPLE_ARRAY_GRAD(tex, coord, dx, dy) tex.SampleGrad(sampler##tex, coord, dx, dy)
		#endif

		float3 triplanar(float3 worldPos, float3 dpdx, float3 dpdy, float scale, float3 blendAxes, int textureIndex) {
			float3 p = worldPos / scale, dx = dpdx / scale, dy = dpdy / scale;
			float3 xProjection = SAMPLE_ARRAY_GRAD(baseTextures, float3(p.y, p.z, textureIndex), dx.yz, dy.yz).rgb * blendAxes.x;
			float3 yProjection = SAMPLE_ARRAY_GRAD(baseTextures, float3(p.x, p.z, textureIndex), dx.xz, dy.xz).rgb * blendAxes.y;
			float3 zProjection = SAMPLE_ARRAY_GRAD(baseTextures, float3(p.x, p.y, textureIndex), dx.xy, dy.xy).rgb * blendAxes.z;
			return xProjection + yProjection + zProjection;
		}

		// Triplanar normal map with UDN blend, returned in world space
		half3 triplanarBump(float3 worldPos, float3 dpdx, float3 dpdy, float3 worldNormal, float scale, float3 blendAxes, int textureIndex) {
			float3 p = worldPos / scale, dx = dpdx / scale, dy = dpdy / scale;

			half3 tnormalX = UnpackScaleNormal(SAMPLE_ARRAY_GRAD(bumpMapTextures, float3(p.z, p.y, textureIndex), dx.zy, dy.zy), 1);
			half3 tnormalY = UnpackScaleNormal(SAMPLE_ARRAY_GRAD(bumpMapTextures, float3(p.x, p.z, textureIndex), dx.xz, dy.xz), 1);
			half3 tnormalZ = UnpackScaleNormal(SAMPLE_ARRAY_GRAD(bumpMapTextures, float3(p.x, p.y, textureIndex), dx.xy, dy.xy), 1);

			// Swizzle world normals into tangent space and apply UDN blend
			tnormalX = half3(tnormalX.xy + worldNormal.zy, worldNormal.x);
			tnormalY = half3(tnormalY.xy + worldNormal.xz, worldNormal.y);
			tnormalZ = half3(tnormalZ.xy + worldNormal.xy, worldNormal.z);

			// Swizzle tangent normals to match world orientation and triblend
			return normalize(
				tnormalX.zyx * blendAxes.x +
				tnormalY.xzy * blendAxes.y +
				tnormalZ.xyz * blendAxes.z
			);
		}

		/* Surf */

		void surf(Input IN, inout SurfaceOutput o) {
			float3 worldNormal = WorldNormalVector(IN, o.Normal);

			// Triplanar projection weights come from the triangle's real facing (#28), not the interpolated vertex normal:
			// terrain normals are creased flat at cliff feet (MeshGenerator.CalculateNormals), which picked the top-down
			// projection for cliff faces and stretched the texture down them. Lighting still uses the smooth normals.
			float3 dpdx = ddx(IN.worldPos);
			float3 dpdy = ddy(IN.worldPos);
			float3 faceNormal = normalize(cross(dpdy, dpdx));
			// Phase 4: blend in the smooth vertex normal where it agrees with the face. Pure face normals switch projection axis
			// abruptly between neighbouring triangles, so a single facet could show a differently mapped, stretched patch with hard
			// edges (the "creases" on mountains). Weighting by the agreement falls back to the face normal on creased cliff feet
			// and container skirts (the #28 case), and the sum can never be zero (a plain 50/50 lerp could, where the two point apart).
			float3 smoothNormal = normalize(IN.frameNormal);
			float3 projectionNormal = normalize(faceNormal + smoothNormal * saturate(dot(faceNormal, smoothNormal)));
			float3 blendAxes = pow(abs(projectionNormal), 3);
			blendAxes /= blendAxes.x + blendAxes.y + blendAxes.z;

			float2 p = IN.layoutCoordinate;
			int2 centre = int2(floor(p));

			// Pass 1: weights for the 3x3 neighbourhood (TerrainCommon.cginc)
			float weights[9];
			int indices[9];
			int layoutIndices[9];
			float totalWeight;
			TileWeights(p, IN.localHeight, weights, indices, layoutIndices, totalWeight);

			// Pass 2: blend albedo and bump of every tile with meaningful weight. Albedo only counts what's shown: the fog overlay
			// covers the rest with alpha = the fogged share, so the terrain under it must be the shown tiles' colour on its own.
			float3 albedo = 0;
			float3 normal = 0;
			float usedWeight = 0;
			float shownWeight = 0;
			float waterWeight = 0;
			float noise = -1;   // the front noise, computed once, only if some tile here is revealing

			[unroll]
			for (int j = 0; j < 9; j++) {
				float weight = weights[j] / max(totalWeight, 1e-5);

				if (weight > minimumWeight || j == 4) {
					int textureIndex = indices[j];
					if (textureIndex < 0) {
						continue;
					}

					usedWeight += weight;

					// Fog of war (#24, #47): nothing to sample for what's still hidden
					float shown = TileShown(IN.worldPos, layoutIndices[j], textureIndex, noise);
					if (shown <= 0) {
						normal += worldNormal * weight;
						continue;
					}

					float scale = indexScale[textureIndex];
					float3 colour = triplanar(IN.worldPos, dpdx, dpdy, scale, blendAxes, textureIndex);
					half3 bump = triplanarBump(IN.worldPos, dpdx, dpdy, worldNormal, scale, blendAxes, textureIndex);

					// Water (#45): two copies of its bump scrolling in different directions make a moving ripple
					if (textureIndex == (int)waterTextureIndex) {
						float t = _Time.y * rippleSpeed;
						half3 rippleA = triplanarBump(IN.worldPos + float3(t, 0, t * 0.6), dpdx, dpdy, worldNormal, scale, blendAxes, textureIndex);
						half3 rippleB = triplanarBump(IN.worldPos + float3(-t * 0.8, 0, t * 0.3), dpdx, dpdy, worldNormal, scale * 1.37, blendAxes, textureIndex);
						bump = normalize(lerp(bump, normalize(rippleA + rippleB), rippleStrength));
						waterWeight += weight * shown;
					}

					albedo += colour * weight * shown;
					shownWeight += weight * shown;
					normal += bump * weight;
				}
			}

			usedWeight = max(usedWeight, 1e-5);
			o.Albedo = albedo / max(shownWeight, 1e-5);

			// Water highlight (#45): BlinnPhong with Gloss 0 is Lambert, so land is unchanged
			float water = waterWeight / max(shownWeight, 1e-5);
			o.Specular = waterShininess;
			o.Gloss = water * waterGloss;

			// Selection and queued-action tints belong to the tile that owns this point (#38), never a neighbour's blend weight.
			// They fade in over tintEdge inside the tile, so the edge is soft but the tint stays on its own tile.
			float2 inTile = frac(p);
			float toEdge = min(min(inTile.x, 1 - inTile.x), min(inTile.y, 1 - inTile.y));
			float tintStrength = smoothstep(0, tintEdge, toEdge);
			int centreIndex = centre.y * mapLayout.x + centre.x;
			if (hasSelection > 0.5 && centre.x - 1 == selection.x && centre.y - 1 == selection.y) {
				o.Albedo *= lerp(float3(1, 1, 1), float3(0, 1, 1), tintStrength);
			}
			if (actionAtIndex[centreIndex] > 0) {
				o.Albedo *= lerp(float3(1, 1, 1), float3(0.75, 0.75, 1), tintStrength);
			}

			// Tile grid lines (#34): a thin line where the layout coordinate crosses a whole number (a tile boundary), sized in
			// screen pixels so it stays crisp at any zoom. Faded on steep faces, where a boundary would paint a stripe down a cliff.
			float2 toBoundary = 0.5 - abs(frac(p) - 0.5);                  // tile units to the nearest boundary, per axis
			float2 pixelsToBoundary = toBoundary / max(fwidth(p), 1e-5);
			float halfWidth = gridLineWidth * 0.5;
			float onLine = 1 - smoothstep(halfWidth, halfWidth + 1, min(pixelsToBoundary.x, pixelsToBoundary.y));
			float flatness = smoothstep(0.35, 0.7, abs(faceNormal.y));
			o.Albedo = lerp(o.Albedo, gridLineColor.rgb, onLine * flatness * gridLineColor.a);
			// The bump blend is a world-space normal, but surface shaders expect o.Normal in tangent space (#27).
			// Writing the world normal directly scrambled the lighting (flat ground lit like a wall, slopes lit from
			// the wrong side). The terrain mesh has tangents for this (MeshData.FinalizeMesh).
			float3 bumpedWorldNormal = normalize(normal / usedWeight);
			o.Normal = normalize(float3(
				dot(bumpedWorldNormal, IN.frameTangent),
				dot(bumpedWorldNormal, IN.frameBinormal),
				dot(bumpedWorldNormal, IN.frameNormal)));
		}
		ENDCG
	}

	FallBack "Mobile/Diffuse"
}
