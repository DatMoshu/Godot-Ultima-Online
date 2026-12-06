// One terrain layer quad: a registered PNG stretched over its tile rect.
//
// The batcher writes the texture across UV 0..1 and the layer opacity into
// the vertex colour. Plain texture times vertex colour, normal alpha
// blending, unshaded: what the PNG holds is what the tile shows (times the
// opacity the editor staged). Same quad winding as the splat meshes
// (0 1 2, 1 3 2), which render.
//
// COLOR in fragment() has ALREADY been multiplied by the texture (the same
// measured fact uo_hue_core.gdshaderinc documents), so the vertex colour is
// carried across in a varying. Multiplying the texture by fragment COLOR
// squared every channel, alpha included: a PNG pixel of 128 drew as 64.

shader_type canvas_item;
render_mode blend_mix, unshaded;

varying vec4 layer_tint;

void vertex() {
	layer_tint = COLOR;
}

void fragment() {
	vec4 t = texture(TEXTURE, UV);
	COLOR = vec4(t.rgb * layer_tint.rgb, t.a * layer_tint.a);
}
