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
// #47 reveal: a tile being revealed (Unknown -> its real type) shows the Unknown look until a noisy front, spreading from where
// sight opened (the mined gap, a new tower), passes over it. A cyan line marks the front. No separate fog mesh: heights are
// already final before a reveal (#28), so only the texture changes.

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

		float2 mapLayout;
		float tileSize;

		float4 mapOffset;

		// Given a layout width and height of 5, plus 2 for overhang in each direction
		float layoutTextures[7*7];
		UNITY_DECLARE_TEX2DARRAY(baseTextures);
		UNITY_DECLARE_TEX2DARRAY(bumpMapTextures);

		float indexPriority[20];
		float indexScale[20];

		// Height band per texture index, in mesh-local height (normalized 0..1), set by MapContainer.SetupMaterialShader (#31).
		// A texture only shows between its low and high edge: water below the water line, ground on its plateau, rock above it.
		float heightLow[20];
		float heightHigh[20];

		// Max width / height per map is 10x10
		float actionAtIndex[10*10];

		float2 selection;

		// Used as a bool. 0 is skip selection calculations
		float hasSelection;

		// Tile grid lines (#34), set by MapContainer.SetupMaterialShader. rgb = colour, a = strength (0 = off). Width in screen pixels.
		float4 gridLineColor;
		float gridLineWidth;

		// Blend tuning, in layout-tile units (one tile is tileSize height samples, so 0.1 = one sample)
		static const float blendFalloff = 0.03;     // exponential falloff distance of a neighbour's influence (#38: narrow band at the boundary; #36 had 0.07)
		static const float priorityReach = 0.0;      // push higher regions past their edge; 0 since #35 keeps slopes inside their own tile
		static const float minimumWeight = 0.004;    // skip sampling tiles below this (normalized) weight
		static const float heightSoftness = 0.025;   // half-width of the fade at a height band edge (0.025 = 2.5 world units, #36)
		static const float tintEdge = 0.04;          // selection / action tints fade in over this distance inside their tile (#38)

		// Water look (#45): a sun highlight on a slowly scrolling ripple. Water texture index from MapContainer.SetupMaterialShader.
		float waterTextureIndex;
		static const float waterShininess = 0.1;    // o.Specular (exponent = 128 x this): lower is a broader sheen
		static const float waterGloss = 0.8;         // highlight strength
		static const float rippleSpeed = 6.0;        // world units per second each ripple layer scrolls
		static const float rippleStrength = 1.0;     // how much of the scrolled ripple replaces the still bump

		// Reveal (#47), per tile of the 7x7 layout (with overhang), set by MapContainer while a reveal animates.
		// revealRadius < 0: not revealing, draw the tile's texture as is. Otherwise the front's distance (world units) from
		// revealOrigin.xy (world x, z): points nearer than it (plus noise) show the real texture, farther ones the Unknown look.
		float revealRadius[7*7];
		float4 revealOrigin[7*7];
		float unknownTextureIndex;
		static const float revealNoiseReach = 45.0;     // world units the noise pushes the front back (a tile is ~100)
		static const float revealSoftness = 4.0;        // world units the texture takes to fade in behind the front
		static const float revealLineWidth = 2.5;       // world units, falloff of the line on either side of the front
		static const float revealTrailLength = 20.0;    // world units of faint glow left behind the front
		static const float3 revealLineColour = float3(0.1, 1.4, 2.0);   // HDR cyan: above the bloom threshold (#46)
		static const float revealTrailStrength = 0.05;
		static const float revealGlowSpill = 0.08;      // tile units the glow fades over past a revealing tile's edge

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

			float4 vertex = v.vertex;

			float layoutCoordinateX = ((vertex.x - mapOffset.r) / (tileSize));
			float layoutCoordinateY = ((-vertex.z - mapOffset.b) / (tileSize));

			o.layoutCoordinate = float2(layoutCoordinateX + 1, layoutCoordinateY + 1);
			o.localHeight = vertex.y;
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

		// Distance from point p to the unit square [tile, tile + 1], in tile units (0 inside)
		float distanceToTile(float2 p, float2 tile) {
			float2 outside = max(max(tile - p, p - (tile + 1)), 0);
			return length(outside);
		}

		// Value noise for the reveal front (#47): world-space, so it's continuous across tiles and containers
		float hash21(float2 p) {
			p = frac(p * float2(123.34, 456.21));
			p += dot(p, p + 45.32);
			return frac(p.x * p.y);
		}

		float valueNoise(float2 p) {
			float2 i = floor(p);
			float2 f = frac(p);
			float2 u = f * f * (3 - 2 * f);
			return lerp(lerp(hash21(i), hash21(i + float2(1, 0)), u.x), lerp(hash21(i + float2(0, 1)), hash21(i + 1), u.x), u.y);
		}

		// 0..1: two octaves, large lobes with a ragged edge
		float frontNoise(float2 xz) {
			return valueNoise(xz / 55.0) * 0.7 + valueNoise(xz / 14.0) * 0.3;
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

			// Pass 1: weights for the 3x3 neighbourhood
			float weights[9];
			int indices[9];
			int layoutIndices[9];
			float glowCloseness = 0;
			int glowIndex = -1;
			float totalWeight = 0;

			[unroll]
			for (int i = 0; i < 9; i++) {
				int2 tile = centre + int2(i % 3 - 1, i / 3 - 1);

				bool inMap = tile.x >= 0 && tile.y >= 0 && tile.x < mapLayout.x && tile.y < mapLayout.y;
				int layoutIndex = tile.y * mapLayout.x + tile.x;
				int textureIndex = inMap ? (int)layoutTextures[layoutIndex] : -1;

				float weight = 0;
				if (textureIndex >= 0) {
					float reach = indexPriority[textureIndex] * priorityReach;
					weight = exp(-(distanceToTile(p, tile) - reach) / blendFalloff);

					// Height band (#31): the distance blend is purely horizontal, so near a bank or cliff foot it put water up the
					// bank and rock out onto flat ground. Fade each *neighbour's* texture outside its region's heights. The owning
					// tile is exempt (#38): since #35 a tile's slope lies inside the tile, so masking it handed the lower part of a
					// mountain's own slope to the ground tile next to it. The small floor keeps a valid blend if every candidate is
					// out of band.
					if (i != 4) {
						float h = IN.localHeight;
						float inBand = smoothstep(heightLow[textureIndex] - heightSoftness, heightLow[textureIndex] + heightSoftness, h)
							* (1 - smoothstep(heightHigh[textureIndex] - heightSoftness, heightHigh[textureIndex] + heightSoftness, h));
						weight *= inBand + 0.001;
					}
				}

				weights[i] = weight;
				indices[i] = textureIndex;
				layoutIndices[i] = inMap ? layoutIndex : -1;

				// Reveal glow (#47): the nearest revealing tile around this point, faded with distance so the line spills a little
				// past a revealing tile into the tiles that stay unexplored instead of stopping flat at their edge
				if (inMap && revealRadius[layoutIndex] >= 0) {
					float closeness = exp(-distanceToTile(p, tile) / revealGlowSpill);
					if (closeness > glowCloseness) {
						glowCloseness = closeness;
						glowIndex = layoutIndex;
					}
				}
				totalWeight += weight;
			}

			// Pass 2: blend albedo and bump of every tile with meaningful weight
			float3 albedo = 0;
			float3 normal = 0;
			float usedWeight = 0;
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

					float scale = indexScale[textureIndex];
					float3 colour = triplanar(IN.worldPos, dpdx, dpdy, scale, blendAxes, textureIndex);
					half3 bump = triplanarBump(IN.worldPos, dpdx, dpdy, worldNormal, scale, blendAxes, textureIndex);

					// Water (#45): two copies of its bump scrolling in different directions make a moving ripple
					if (textureIndex == (int)waterTextureIndex) {
						float t = _Time.y * rippleSpeed;
						half3 rippleA = triplanarBump(IN.worldPos + float3(t, 0, t * 0.6), dpdx, dpdy, worldNormal, scale, blendAxes, textureIndex);
						half3 rippleB = triplanarBump(IN.worldPos + float3(-t * 0.8, 0, t * 0.3), dpdx, dpdy, worldNormal, scale * 1.37, blendAxes, textureIndex);
						bump = normalize(lerp(bump, normalize(rippleA + rippleB), rippleStrength));
						waterWeight += weight;
					}

					// Reveal (#47): ahead of the front the tile still looks Unknown. Per blended tile, so a revealing tile's
					// neighbour band follows the same front.
					float radius = revealRadius[layoutIndices[j]];
					if (radius >= 0) {
						if (noise < 0) {
							noise = frontNoise(IN.worldPos.xz);
						}
						float ahead = radius - (distance(IN.worldPos.xz, revealOrigin[layoutIndices[j]].xy) + noise * revealNoiseReach);
						float shown = smoothstep(0, revealSoftness, ahead);
						if (shown < 1) {
							int unknownIndex = (int)unknownTextureIndex;
							float3 unknownColour = triplanar(IN.worldPos, dpdx, dpdy, indexScale[unknownIndex], blendAxes, unknownIndex);
							colour = lerp(unknownColour, colour, shown);
						}
					}

					albedo += colour * weight;
					normal += bump * weight;
					usedWeight += weight;
				}
			}

			usedWeight = max(usedWeight, 1e-5);
			o.Albedo = albedo / usedWeight;
			o.Emission = 0;
			if (glowIndex >= 0) {
				if (noise < 0) {
					noise = frontNoise(IN.worldPos.xz);
				}
				float ahead = revealRadius[glowIndex] - (distance(IN.worldPos.xz, revealOrigin[glowIndex].xy) + noise * revealNoiseReach);
				float frontLine = exp(-abs(ahead) / revealLineWidth);
				float trail = ahead > 0 ? exp(-ahead / revealTrailLength) * revealTrailStrength : 0;
				o.Emission = revealLineColour * (frontLine + trail) * glowCloseness;
			}

			// Water highlight (#45): BlinnPhong with Gloss 0 is Lambert, so land is unchanged
			float water = waterWeight / usedWeight;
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
