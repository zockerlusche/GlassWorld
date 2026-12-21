// Cloud pattern (B2-5 R23, A1505/B2594), shared by the sky (island_sky.gdshader) and the shadows the clouds lay on
// the land (warm_comic.gdshaderinc): one tiling picture of value noise (CloudPattern.cs, set by NatureLook as the global
// cloud_pattern; pattern_texels_per_cell texels per cell, it repeats after 16 cells) - one texture read per pixel, no noise computed here
// (R18). Both drift by the global cloud_drift (x, z: cells the pattern has moved with the wind; set per frame, held in
// a pause; wrapped at the period, so it never jumps). cloud_shadow: x = strength of the shadow now (0 = none: clear
// sky, full cover, night), y = cover of the sky (0..1), z = softness of the edges, w = 1 / metres per cell on the
// ground. Presentation only.

const float CLOUD_CELLS = 16.0;

global uniform sampler2D cloud_pattern : filter_linear_mipmap, repeat_enable;
global uniform vec4 cloud_drift;
global uniform vec4 cloud_shadow;

float cloud_pattern_at(vec2 p) {
	return texture(cloud_pattern, (p - cloud_drift.xy) / CLOUD_CELLS).r;
}

// How much cloud lies at pattern place p (0..1) under a cover share and edge softness: no cover shows no cloud at
// all, a full cover hides everything.
float cloud_cover_at(vec2 p, float cover, float edge) {
	// The edges of the step must differ (review GW3 #183), whatever softness is set.
	float soft = max(edge, 0.01);
	float limit = 1.0 - cover * (1.0 + soft);
	return smoothstep(limit, limit + soft, cloud_pattern_at(p));
}

// The same pattern as patches on the ground: the cover is the share of the land in shadow, so even a mostly covered
// sky leaves sunny gaps that drift (the pattern's values lie mostly between 0.2 and 0.8).
float cloud_patch_at(vec2 p, float cover, float edge) {
	float soft = max(edge, 0.01);
	float limit = 0.8 - 0.6 * cover - 0.5 * soft;
	return smoothstep(limit, limit + soft, cloud_pattern_at(p));
}

// The share of the sun light that reaches a place of the world under the drifting clouds (1 = no shadow).
float cloud_sun(vec3 world) {
	if (cloud_shadow.x <= 0.0) {
		return 1.0;
	}

	return 1.0 - cloud_shadow.x * cloud_patch_at(world.xz * cloud_shadow.w, cloud_shadow.y, cloud_shadow.z);
}
