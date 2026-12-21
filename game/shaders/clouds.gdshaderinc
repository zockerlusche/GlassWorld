// Cloud pattern (B2-5 R23, A1505/B2594), shared by the sky (island_sky.gdshader) and the shadows the clouds lay on
// the land (warm_comic.gdshaderinc): one value noise in cells, the same in both, which repeats after CLOUD_PERIOD
// cells, so the drift (CloudDrift.cs, wrapped at that period) never jumps. Both drift by the global cloud_drift
// (x, z: cells the pattern has moved with the wind; set per frame by NatureLook, held in a pause). cloud_shadow:
// x = strength of the shadow now (0 = none: clear sky, full cover, night), y = cover of the sky (0..1), z = softness
// of the edges, w = 1 / metres per cell on the ground. Presentation only.

const float CLOUD_PERIOD = 256.0;

global uniform vec4 cloud_drift;
global uniform vec4 cloud_shadow;

float cloud_hash(vec2 i) {
	vec3 p = fract(vec3(i.x, i.y, 7.0) * vec3(0.1031, 0.1030, 0.0973));
	p += dot(p, p.yxz + 33.33);
	return fract((p.x + p.y) * p.z);
}

float cloud_noise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	float a = cloud_hash(mod(i, CLOUD_PERIOD));
	float b = cloud_hash(mod(i + vec2(1.0, 0.0), CLOUD_PERIOD));
	float c = cloud_hash(mod(i + vec2(0.0, 1.0), CLOUD_PERIOD));
	float d = cloud_hash(mod(i + vec2(1.0, 1.0), CLOUD_PERIOD));
	return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}

// How much cloud lies at pattern place p (0..1) under a cover share and edge softness: no cover shows no cloud at
// all, a full cover hides everything. The octaves are whole multiples of the period, so they repeat with it.
float cloud_pattern(vec2 p) {
	vec2 q = p - cloud_drift.xy;
	return 0.6 * cloud_noise(q) + 0.3 * cloud_noise(q * 2.0 + vec2(13.0, 7.0)) + 0.1 * cloud_noise(q * 4.0 + vec2(3.0, 29.0));
}

float cloud_cover_at(vec2 p, float cover, float edge) {
	// The edges of the step must differ (review GW3 #183), whatever softness is set.
	float soft = max(edge, 0.01);
	float limit = 1.0 - cover * (1.0 + soft);
	return smoothstep(limit, limit + soft, cloud_pattern(p));
}

// The same pattern as patches on the ground: the cover is the share of the land in shadow, so even a mostly covered
// sky leaves sunny gaps that drift (the pattern's values lie mostly between 0.2 and 0.8).
float cloud_patch_at(vec2 p, float cover, float edge) {
	float soft = max(edge, 0.01);
	float limit = 0.8 - 0.6 * cover - 0.5 * soft;
	return smoothstep(limit, limit + soft, cloud_pattern(p));
}

// The share of the sun light that reaches a place of the world under the drifting clouds (1 = no shadow).
float cloud_sun(vec3 world) {
	if (cloud_shadow.x <= 0.0) {
		return 1.0;
	}

	return 1.0 - cloud_shadow.x * cloud_patch_at(world.xz * cloud_shadow.w, cloud_shadow.y, cloud_shadow.z);
}
