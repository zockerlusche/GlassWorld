// A1394 part 6b (B9 R28, A3161): a mark the core keeps on a thing, drawn over the thing's own shape (a copy of its mesh,
// a little larger): notches - short parallel grooves across the top; lines - two wavy lines drawn over the top. Colour,
// repeats, width and strength come from look/objects.json marks. The pattern sits in the shape's own space, so it stays
// on the thing however it is turned or sized.
shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, cull_back, shadows_disabled;

uniform vec4 mark_color : source_color = vec4(0.2, 0.17, 0.17, 1.0);
uniform int pattern = 0;
uniform float density = 12.0;
uniform float width = 0.2;
uniform float strength = 0.9;

varying vec3 local_pos;

void vertex() {
	local_pos = VERTEX;
}

void fragment() {
	float a = 0.0;
	if (pattern == 0) {
		float groove = step(fract(local_pos.x * density), width);
		float row = 1.0 - smoothstep(0.08, 0.11, abs(local_pos.z));
		a = groove * row;
	} else {
		float wave = 0.05 * sin(local_pos.x * density);
		float first = 1.0 - smoothstep(width * 0.6, width, abs(local_pos.z - 0.06 - wave));
		float second = 1.0 - smoothstep(width * 0.6, width, abs(local_pos.z + 0.07 + wave));
		a = max(first, second) * (1.0 - smoothstep(0.26, 0.32, abs(local_pos.x)));
	}
	a *= step(0.0, local_pos.y);
	ALBEDO = mark_color.rgb;
	ALPHA = a * strength;
}
