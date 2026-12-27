shader_type spatial;
render_mode cull_disabled, diffuse_lambert, specular_disabled;

uniform sampler2D art : filter_linear_mipmap_anisotropic, repeat_disable;
// Packed BC1 pages are filtered in display space in ClassicUO.
uniform sampler2D page_art : filter_linear_mipmap, repeat_disable;
uniform sampler2D page_coverage : hint_default_white, filter_linear_mipmap, repeat_disable;
uniform bool packed_page = false;
// The page holds paint cut from the player's own art (ArtSheet), not an installed model's.
uniform bool art_sheet = false;
uniform float grid_weight = 0.0;
// GUO samples native art one texel at a time. Filtering it is the player's choice (UohdSmoothArt, ADR-0062).
uniform bool smooth_art = false;
uniform sampler2D hues : source_color, filter_nearest, repeat_disable;
uniform sampler2D light_data : filter_nearest, repeat_disable;
uniform sampler2D light_atlas : filter_linear, repeat_disable;
uniform sampler2D light_ramps : filter_nearest, repeat_disable;
varying vec3 scene_point;
varying vec3 reflectance;
varying float receiver;
uniform vec3 daylight = vec3(1.0);
uniform bool shaded = true;
uniform bool mobile = false;
// MobileMesh.fx textured finish. Opaque mobile atlases carry the linear
// specular mask in alpha after resolving any regional color overrides.
uniform vec4 mobile_half = vec4(0.0);
uniform vec2 mobile_finish = vec2(0.0);

// Resolve coincident faces along the view ray. Keep projected XY unchanged
// so bias cannot open seams at joints or shift the silhouette while zooming.
void vertex() {
    scene_point = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    float rank = floor(UV2.y / 128.0);
    UV2.y -= rank * 128.0;
    vec4 view = MODELVIEW_MATRIX * vec4(VERTEX, 1.0);
    float offset = rank * 0.0001;
    if (PROJECTION_MATRIX[3][3] == 0.0 && view.z < -0.001)
        view.xy *= 1.0 + offset / view.z;
    view.z += offset;
    POSITION = PROJECTION_MATRIX * view;
}

vec3 display_rgb(vec3 rgb) {
    return OUTPUT_IS_SRGB ? rgb : mix(12.92 * rgb, 1.055 * pow(rgb, vec3(1.0/2.4)) - 0.055,
        greaterThan(rgb, vec3(0.0031308)));
}

vec3 linear_rgb(vec3 c) {
    return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), greaterThan(c, vec3(0.04045)));
}

vec3 scene_rgb(vec3 c) {
    return OUTPUT_IS_SRGB ? c : linear_rgb(c);
}

// Compatibility converts EMISSION with a cubic approximation to sRGB.
// Invert that curve for dark colours so night levels survive the round trip.
vec3 compatibility_emission(vec3 value) {
    vec3 target = linear_rgb(value);
    vec3 x = value;
    for (int i = 0; i < 3; i++) {
        vec3 approx = x * (x * (0.305306011 * x + 0.682171111) + 0.012522878);
        vec3 slope = x * (0.915918033 * x + 1.364342222) + 0.012522878;
        x += (target - approx) / slope;
    }
    return x;
}

vec4 page_sample(vec2 uv) {
    vec2 size = vec2(textureSize(page_art, 0));
    vec2 px = uv * size;
    vec2 dx = dFdx(px), dy = dFdy(px);
    vec4 c = texture(page_art, uv);
    // Take the smaller alpha so RGBA decoders never apply coverage twice.
    c.a = min(c.a, texture(page_coverage, uv).r);
    // MinLinearMagPointMipLinear. Cutout samples contribute black to the
    // bilinear sum, so restore the colour of the covered portion first.
    // A hard switch at a one-texel footprint shimmers across entire
    // faces as the orbit takes them through the minification threshold.
    float footprint = max(dot(dx, dx), dot(dy, dy));
    float point = smooth_art ? max(grid_weight, 1.0 - smoothstep(0.7, 1.3, footprint)) : 1.0;
    if (point > 0.0) {
        // Keep the texel centre sharp, but blend across its outer eighth
        // so a subpixel turn cannot flip a whole row to its neighbour.
        vec2 edge = floor(px + 0.5);
        vec2 sharp = smooth_art ? edge + clamp((px - edge) * 4.0, vec2(-0.5), vec2(0.5)) : floor(px) + 0.5;
        // PointClamp in FNA still chooses a mip level when a projected
        // surface recedes, especially along the short axis of a 2:1 tile.
        float level = max(0.0, floor(0.5 * log2(max(footprint, 1.0)) + 0.5));
        if (art_sheet && !smooth_art && grid_weight > 0.5) {
            // On the aligned grid the player's own art shows single texels of the full picture, as in fragment().
            // A mean of four would also depend on where on the sheet the piece happens to lie. So would the row
            // when a pixel hits the boundary between two of them, as it does in every column of a level 2:1 face
            // and in every second one of a wall: take the second row, as there.
            level = 0.0;
            sharp = floor(px + dy * 0.125) + 0.5;
        }
        float span = exp2(level);
        vec2 sample_px = level > 0.0 ? (floor(px / span) + 0.5) * span : sharp;
        vec4 sample_color = textureLod(page_art, sample_px / size, level);
        sample_color.a = min(sample_color.a, textureLod(page_coverage, sample_px / size, level).r);
        c = mix(c, sample_color, point);
    }
    return vec4(scene_rgb(clamp(c.rgb / max(c.a, 1.0 / 255.0), 0.0, 1.0)), c.a);
}

void fragment() {
    int flags = int(round(UV2.y));
    if (packed_page && (flags & 16) != 0 && !FRONT_FACING) discard;
    if (packed_page && !FRONT_FACING) NORMAL = -NORMAL;
    vec4 texel = packed_page ? page_sample(UV) : texture(art, UV);
    int kind = packed_page || mobile ? 0 : flags & 96;
    // A fallback mobile is an upright sprite, without a facing penalty.
    receiver = mobile || kind == 96 ? 0.0 : (kind != 0 ? 2.0 : 1.0);
    if (kind == 96) {
        texel = texelFetch(art, ivec2(UV * vec2(textureSize(art, 0))), 0);
    } else if (!smooth_art && !packed_page && !mobile) {
        vec2 size = vec2(textureSize(art, 0));
        vec2 px = UV * size;
        vec2 across = dFdx(px), row = dFdy(px);
        // On the aligned grid read the full texture, as ClassicUO does. Elsewhere far ground would
        // sparkle, so take one texel of the nearest mip level (only terrain pages carry any).
        float reach = kind == 0 || grid_weight > 0.5 ? 1.0 : max(max(dot(across, across), dot(row, row)), 1.0);
        int level = int(floor(0.5 * log2(reach) + 0.5));
        if (grid_weight > 0.0 && (flags & 32) != 0 && dot(row, row) > 2.25) px += row * 0.125;
        ivec2 mip = textureSize(art, level);
        texel = texelFetch(art, ivec2(clamp(px / size, vec2(0.0), vec2(0.99999)) * vec2(mip)), level);
    } else if (grid_weight > 0.0 && kind != 0) {
        vec2 size = vec2(textureSize(art, 0));
        vec2 px = UV * size;
        // A 2:1 diamond hits the boundary between two source rows. Select
        // the second row consistently, even with half-precision mesh UVs.
        vec2 row = dFdy(px);
        if ((flags & 32) != 0 && dot(row, row) > 2.25) px += row * 0.125;
        texel = mix(texel, texelFetch(art, ivec2(clamp(px, vec2(0.0), size - 1.0)), 0), grid_weight);
    }
    if (mobile_half.w <= 0.0 && texel.a < 0.5) discard;
    // UO blends these. Here a see-through piece shows every second pixel, and lightning loses the dark rim that
    // vanishes when its light is added (WorldSurface.SeeThrough, LightOnly).
    int blend = int(round(UV2.x)) >> 15;
    if ((blend & 1) != 0 && ((int(FRAGCOORD.x) + int(FRAGCOORD.y)) & 1) == 0) discard;
    if ((blend & 2) != 0 && max(texel.r, max(texel.g, texel.b)) < 0.25) discard;
    // Pixels outside a foliage cutout are transparent black in the art
    // atlas. Keep that black out of the filtered leaf colour.
    if (!packed_page && !mobile && (flags & 16) != 0)
        texel.rgb = min(texel.rgb / texel.a, vec3(1.0));
    // FNA interpolates land texels and mip levels in display space.
    vec3 rgb = packed_page ? texel.rgb : scene_rgb(texel.rgb);
    int mode = flags & 3;
    vec3 display = display_rgb(rgb);
    float shade = floor(display.r * 32.0);
    float spread = max(display.r, max(display.g, display.b)) - min(display.r, min(display.g, display.b));
    bool neutral = spread <= (packed_page ? 8.01 / 255.0 : 0.0);
    if (mobile) {
        vec3 tint = COLOR.rgb * display;
        if (mobile_half.w > 0.0) {
            vec3 n = NORMAL * inversesqrt(max(dot(NORMAL, NORMAL), 0.00001));
            float mask = texel.a * mobile_finish.y;
            float nh = clamp(dot(n, mobile_half.xyz), 0.0, 1.0);
            float lobe = pow(nh, max(1.0, mobile_half.w) * 0.5);
            float reflection = lobe * (0.48 + lobe * (0.56 + 0.45 * lobe * lobe));
            vec3 key = 2.0 * mobile_half.z * mobile_half.xyz - vec3(0.0, 0.0, 1.0);
            float curved = 0.84 + 0.30 * smoothstep(-0.45, 0.98, dot(n, key));
            float gloss = COLOR.a * mobile_finish.x;
            tint *= 2.0 * mix(1.0, curved, clamp(gloss * 48.0, 0.0, 1.0));
            tint += vec3(gloss * reflection * mask * (1.0 + 3.4 * clamp(1.0 - mask * 1.35, 0.0, 1.0)));
        }
        bool painted = (flags & 32) != 0;
        // MobileMesh.fx resolves painted skin at full precision. Other
        // materials and their hue column share the same five-bit channels.
        tint = clamp(tint, 0.0, 1.0);
        bool animal = (flags & 16) != 0;
        float coverage = clamp(fract(UV2.y) * 4.0, 0.0, 1.0);
        tint = animal ? display_rgb(scene_rgb(tint) * pow(coverage, 1.4)) : tint * pow(coverage, 0.875);
        vec3 q = animal ? floor(floor(tint * 255.0 + 0.5) / 8.0) : floor(tint * 31.0 + 0.5);
        if (all(equal(q, vec3(0.0)))) q = animal ? vec3(0.0, 0.0, 1.0) : vec3(1.0);
        shade = painted ? round(dot(tint, vec3(0.2126, 0.7152, 0.0722)) * 31.0) : q.r;
        neutral = q.r == q.g && q.g == q.b;
        rgb = scene_rgb(painted ? tint : (q * 8.0 + floor(q / 4.0)) / 255.0);
    }
    if (mode == 1 || (mode == 2 && neutral)) {
        int h = int(round(UV2.x)) & 16383;
        rgb = texelFetch(hues, ivec2((h % 16) * 32 + min(31, int(shade)), h / 16), 0).rgb;
    }
    float glow = 0.0;
    if ((flags & 12) != 0 && shaded) {
        // ClassicUO EmissionKey separates warm glass and white flame cores
        // from their unlit supports in the very same mesh.
        vec3 c = display_rgb(rgb);
        float high = max(c.r, max(c.g, c.b));
        float low = min(c.r, min(c.g, c.b));
        float saturation = (high - low) / max(high, 0.0001);
        float warm = step(c.b, c.g) * step(c.g, c.r * 1.2);
        float color_key = warm * smoothstep(0.55, 0.75, high) * smoothstep(0.45, 0.65, saturation);
        float core = smoothstep(0.86, 0.96, low) * step(c.b, c.r);
        glow = (flags & 8) != 0 ? 1.0 : max(color_key, core);
    }
    ALBEDO = shaded ? rgb * (1.0 - glow) : vec3(0.0);
    // ClassicUO multiplies the resolved art by the light buffer in display
    // space. Apply it once, including on already shaded mobile pixels.
    vec3 ambient = !shaded || daylight.x >= 1.0 ? rgb : scene_rgb(display_rgb(rgb) * daylight);
    EMISSION = mix(ambient, mobile ? rgb : rgb * (2.0 - rgb), glow);
    if (OUTPUT_IS_SRGB) {
        reflectance = ALBEDO;
        ALBEDO = vec3(1.0);
        EMISSION = compatibility_emission(EMISSION);
    }
    ROUGHNESS = 1.0;
}

// WorldLighting3D supplies a projected light texture for each source.
// Keep its horizontal falloff all the way from the floor to the flame.
mat3 light_basis(int row) {
    return mat3(texelFetch(light_data, ivec2(0, row), 0).xyz,
                texelFetch(light_data, ivec2(1, row), 0).xyz,
                texelFetch(light_data, ivec2(2, row), 0).xyz);
}

void light() {
    int sky_row = textureSize(light_data, 0).y - 1;
    mat3 stretch = light_basis(sky_row - 1);
    vec3 n = normalize(stretch * mat3(INV_VIEW_MATRIX) * NORMAL);
    vec3 gain = vec3(0.0);
    if (LIGHT_IS_DIRECTIONAL) {
        vec3 direction = texelFetch(light_data, ivec2(0, sky_row), 0).xyz;
        vec3 direct = texelFetch(light_data, ivec2(1, sky_row), 0).xyz;
        float cosine = dot(n, direction);
        float facing = receiver == 0.0 ? 0.7 : clamp(cosine, 0.0, 1.0);
        if (receiver == 2.0 && n.y < 0.98) {
            float wrap = max(0.5 - abs(cosine), 0.0);
            facing += 0.5 * wrap * wrap;
        }
        gain = direct * (facing * ATTENUATION);
    } else {
        int row = int(round(LIGHT_COLOR.r / PI));
        vec4 source = texelFetch(light_data, ivec2(0, row), 0);
        vec4 rect = texelFetch(light_data, ivec2(1, row), 0);
        vec4 params = texelFetch(light_data, ivec2(2, row), 0);
        vec3 delta = light_basis(0) * scene_point - source.xyz;
        vec3 away = delta;
        away.y -= clamp(delta.y, -source.w, 0.0);
        float dist = length(away);
        if (dist < params.x && ATTENUATION > 0.0) {
            float across = length(away.xz);
            vec2 ground = across > 0.001 ? away.xz * (dist / across) : vec2(0.707107 * dist);
            vec2 offset = 22.0 * vec2(ground.x - ground.y, ground.x + ground.y);
            if (all(lessThan(abs(offset), rect.zw))) {
                vec2 uv = (rect.xy + offset) / vec2(textureSize(light_atlas, 0));
                float reach = textureLod(light_atlas, uv, 0.0).r;
                float cosine = -dot(n, delta) / max(length(delta), 0.0001);
                float facing = receiver == 0.0 ? 1.0 : (receiver == 2.0 && n.y < 0.98
                    ? smoothstep(-0.65, 0.5, cosine) : clamp((cosine + 0.35) / 0.85, 0.0, 1.0));
                float fade = 1.0 - pow(length(stretch * delta) / params.w, 4.0);
                float shadow = min(1.0, ATTENUATION / max(fade * fade, 0.0001));
                float gray = clamp(reach * facing * shadow * params.y, 0.0, 1.0);
                gain = vec3(gray);
                if (params.z > 0.0 && gray > 0.0)
                    gain = textureLod(light_ramps, vec2(gray, (params.z - 0.5) / 63.0), 0.0).rgb;
                if (params.z < 0.0) {
                    int h = int(-params.z);
                    vec3 hue = display_rgb(texelFetch(hues, ivec2((h % 16) * 32 + 22, h / 16), 0).rgb);
                    gain *= hue / max(0.0001, max(hue.r, max(hue.g, hue.b)));
                }
            }
        }
    }

    if (any(greaterThan(gain, vec3(0.0)))) {
        // The light buffer is additive and saturates in display space.
        if (OUTPUT_IS_SRGB) {
            // Compatibility composites shadowed lights in separate passes.
            DIFFUSE_LIGHT += linear_rgb(reflectance * min(gain, vec3(1.0) - daylight));
        } else {
            vec3 art_rgb = display_rgb(ALBEDO);
            vec3 base = scene_rgb(art_rgb * daylight);
            vec3 previous = display_rgb(base + DIFFUSE_LIGHT * ALBEDO);
            vec3 lit = scene_rgb(min(art_rgb, previous + art_rgb * gain));
            DIFFUSE_LIGHT = max(lit - base, vec3(0.0)) / max(ALBEDO, vec3(0.00001));
        }
    }
}
