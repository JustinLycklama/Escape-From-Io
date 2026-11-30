// Shared by the terrain shader (TerrainSelectionMobile) and the fog-of-war overlay (TerrainFog), so both blend the 3x3
// layout tiles, the reveal front and the fog identically. All uniforms are set per container by MapContainer.
#ifndef TERRAIN_COMMON_INCLUDED
#define TERRAIN_COMMON_INCLUDED

float2 mapLayout;
float tileSize;
float4 mapOffset;

// Given a layout width and height of 5, plus 2 for overhang in each direction
float layoutTextures[7*7];

float indexPriority[20];

// Height band per texture index, in mesh-local height (normalized 0..1), set by MapContainer.SetupMaterialShader (#31).
// A texture only shows between its low and high edge: water below the water line, ground on its plateau, rock above it.
float heightLow[20];
float heightHigh[20];

// Blend tuning, in layout-tile units (one tile is tileSize height samples, so 0.1 = one sample)
static const float blendFalloff = 0.03;     // exponential falloff distance of a neighbour's influence (#38: narrow band at the boundary; #36 had 0.07)
static const float priorityReach = 0.0;      // push higher regions past their edge; 0 since #35 keeps slopes inside their own tile
static const float minimumWeight = 0.004;    // skip sampling tiles below this (normalized) weight
static const float heightSoftness = 0.025;   // half-width of the fade at a height band edge (0.025 = 2.5 world units, #36)

// Reveal (#47), per tile of the 7x7 layout (with overhang), set by MapContainer while a reveal animates.
// revealRadius < 0: not revealing, draw the tile as is. Otherwise the front's distance (world units) from revealOrigin.xy
// (world x, z): points nearer than it (plus noise) are revealed, farther ones are still fog of war.
float revealRadius[7*7];
float4 revealOrigin[7*7];
float unknownTextureIndex;
static const float revealNoiseReach = 45.0;     // world units the noise pushes the front back (a tile is ~100)
static const float revealSoftness = 4.0;        // world units the terrain takes to fade in behind the front
static const float revealLineWidth = 2.5;       // world units, falloff of the line on either side of the front
static const float revealTrailLength = 20.0;    // world units of faint glow left behind the front
static const float3 revealLineColour = float3(0.1, 1.4, 2.0);   // HDR cyan: above the bloom threshold (#46)
static const float revealTrailStrength = 0.05;
static const float revealGlowSpill = 0.08;      // tile units the glow fades over past a revealing tile's edge

// Fog of war (#24): unexplored tiles (and revealing ones ahead of the front) are covered by a dark drifting haze. It's drawn by
// the TerrainFog overlay in the transparent queue, after ambient occlusion (#46), which would otherwise shade the hidden
// terrain's creases. The pattern is read where the view ray crosses a level plane above the highest ground, not on the
// terrain surface, so it doesn't trace the shapes underneath either.
static const float fogPlaneHeight = 110.0;       // world y, above every mountain (heights are 0..100)
static const float fogScale = 40.0;              // world units of the cloud patches (a tile is ~100): small, model-railway scale
static const float2 fogDriftA = float2(6.0, 2.5);    // world units per second
static const float2 fogDriftB = float2(-3.0, 4.0);
static const float3 fogDark = float3(0.035, 0.045, 0.062);
static const float3 fogLight = float3(0.180, 0.205, 0.250);

// Layout coordinate (tile units, +1 for the overhang ring) of a mesh-local vertex
float2 LayoutCoordinateOf(float4 vertex) {
	return float2((vertex.x - mapOffset.r) / tileSize + 1, (-vertex.z - mapOffset.b) / tileSize + 1);
}

// Distance from point p to the unit square [tile, tile + 1], in tile units (0 inside)
float distanceToTile(float2 p, float2 tile) {
	float2 outside = max(max(tile - p, p - (tile + 1)), 0);
	return length(outside);
}

// #26: every pixel takes a weighted blend of the 3x3 layout tiles around it. A tile's weight falls off exponentially with the
// distance from the pixel to that tile's square, so the blend is continuous across edges and rounds off at corners.
// Height band (#31): the distance blend is purely horizontal, so near a bank or cliff foot it put water up the bank and rock
// out onto flat ground. Fade each *neighbour's* texture outside its region's heights. The owning tile is exempt (#38): since
// #35 a tile's slope lies inside the tile, so masking it handed the lower part of a mountain's own slope to the ground tile
// next to it. The small floor keeps a valid blend if every candidate is out of band.
void TileWeights(float2 p, float localHeight, out float weights[9], out int indices[9], out int layoutIndices[9], out float totalWeight) {
	int2 centre = int2(floor(p));
	totalWeight = 0;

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

			if (i != 4) {
				float inBand = smoothstep(heightLow[textureIndex] - heightSoftness, heightLow[textureIndex] + heightSoftness, localHeight)
					* (1 - smoothstep(heightHigh[textureIndex] - heightSoftness, heightHigh[textureIndex] + heightSoftness, localHeight));
				weight *= inBand + 0.001;
			}
		}

		weights[i] = weight;
		indices[i] = textureIndex;
		layoutIndices[i] = inMap ? layoutIndex : -1;
		totalWeight += weight;
	}
}

// Value noise for the reveal front (#47) and the fog (#24): world-space, so it's continuous across tiles and containers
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

// How far the reveal front is past this point (world units, > 0 = revealed), for a revealing tile (#47)
float RevealAhead(float3 worldPos, int layoutIndex, inout float noise) {
	if (noise < 0) {
		noise = frontNoise(worldPos.xz);
	}
	return revealRadius[layoutIndex] - (distance(worldPos.xz, revealOrigin[layoutIndex].xy) + noise * revealNoiseReach);
}

// 1 where this tile shows its terrain, 0 where it's still fog of war
float TileShown(float3 worldPos, int layoutIndex, int textureIndex, inout float noise) {
	if (textureIndex == (int)unknownTextureIndex) {
		return 0;
	}
	if (revealRadius[layoutIndex] < 0) {
		return 1;
	}
	return smoothstep(0, revealSoftness, RevealAhead(worldPos, layoutIndex, noise));
}

// The cyan line on the reveal front (#47): from the nearest revealing tile around this point, faded with distance so the line
// spills a little past a revealing tile into the tiles that stay unexplored instead of stopping flat at their edge
float3 RevealGlow(float2 p, float3 worldPos, inout float noise) {
	int2 centre = int2(floor(p));
	float closeness = 0;
	int glowIndex = -1;

	[unroll]
	for (int i = 0; i < 9; i++) {
		int2 tile = centre + int2(i % 3 - 1, i / 3 - 1);
		bool inMap = tile.x >= 0 && tile.y >= 0 && tile.x < mapLayout.x && tile.y < mapLayout.y;
		int layoutIndex = tile.y * mapLayout.x + tile.x;
		if (inMap && revealRadius[layoutIndex] >= 0) {
			float c = exp(-distanceToTile(p, tile) / revealGlowSpill);
			if (c > closeness) {
				closeness = c;
				glowIndex = layoutIndex;
			}
		}
	}

	if (glowIndex < 0) {
		return 0;
	}
	float ahead = RevealAhead(worldPos, glowIndex, noise);
	float frontLine = exp(-abs(ahead) / revealLineWidth);
	float trail = ahead > 0 ? exp(-ahead / revealTrailLength) * revealTrailStrength : 0;
	return revealLineColour * (frontLine + trail) * closeness;
}

// Fog of war colour (#24) at a terrain point, from the pattern on the fog plane along the view ray
float3 FogColour(float3 worldPos) {
	float3 toPoint = worldPos - _WorldSpaceCameraPos;
	float along = (fogPlaneHeight - _WorldSpaceCameraPos.y) / min(toPoint.y, -0.001);
	float2 q = _WorldSpaceCameraPos.xz + toPoint.xz * along;
	float t = _Time.y;
	// The finer layers are rotated, so the value noise's square grid doesn't line up between layers
	float2 r1 = mul(float2x2(0.8, -0.6, 0.6, 0.8), q);
	float2 r2 = mul(float2x2(0.28, 0.96, -0.96, 0.28), q);
	float patches = valueNoise((q + t * fogDriftA) / fogScale) * 0.6 + valueNoise((r1 + t * fogDriftB) / (fogScale * 0.43)) * 0.4;
	float detail = valueNoise((r2 - t * fogDriftA * 0.7) / (fogScale * 0.3));
	float wisps = smoothstep(0.3, 0.8, patches) * 0.8 + detail * 0.2;
	return lerp(fogDark, fogLight, saturate(wisps));
}

#endif
