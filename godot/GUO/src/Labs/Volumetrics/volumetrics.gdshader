// SPDX-License-Identifier: BSD-2-Clause
shader_type canvas_item;
render_mode unshaded;

uniform sampler2D surface_buffer : filter_nearest, repeat_disable;
uniform sampler2D light_buffer : filter_linear, repeat_disable;
uniform vec2 surface_origin;
uniform float seconds = 0.0;
uniform float daylight = 0.5;
uniform vec3 fire_pos = vec3(1434.5, 1697.5, 2.5);
uniform vec3 chimney_pos = vec3(1437.5, 1692.5, 21.5);
uniform int light_count = 0;
uniform vec4 light_pos[12];
uniform vec4 light_col[12];

float hash31(vec3 p) {
    p = fract(p * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return fract((p.x + p.y) * p.z);
}

float noise3d(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float n000 = hash31(i + vec3(0.0, 0.0, 0.0));
    float n100 = hash31(i + vec3(1.0, 0.0, 0.0));
    float n010 = hash31(i + vec3(0.0, 1.0, 0.0));
    float n110 = hash31(i + vec3(1.0, 1.0, 0.0));
    float n001 = hash31(i + vec3(0.0, 0.0, 1.0));
    float n101 = hash31(i + vec3(1.0, 0.0, 1.0));
    float n011 = hash31(i + vec3(0.0, 1.0, 1.0));
    float n111 = hash31(i + vec3(1.0, 1.0, 1.0));
    float nx00 = mix(n000, n100, f.x);
    float nx10 = mix(n010, n110, f.x);
    float nx01 = mix(n001, n101, f.x);
    float nx11 = mix(n011, n111, f.x);
    return mix(mix(nx00, nx10, f.y), mix(nx01, nx11, f.y), f.z);
}

float fbm3d(vec3 p) {
    float v = 0.0;
    float a = 0.55;
    for (int i = 0; i < 3; i++) {
        v += a * noise3d(p);
        p = p * 2.07 + vec3(13.1, 7.7, 5.3);
        a *= 0.48;
    }
    return v;
}

float smoke_plume_density(vec3 p, vec3 base, float base_rad, float max_h) {
    float h = p.z - base.z;
    if (h < -0.5 || h > max_h) return 0.0;
    float hn = clamp(h / max_h, 0.0, 1.0);
    vec2 wind = vec2(0.11, -0.06) * h;
    vec2 curl = vec2(
        sin(h * 0.28 - seconds * 1.8 + base.x),
        cos(h * 0.24 - seconds * 1.4 + base.y)
    ) * (0.14 + 0.035 * h);
    float dist = length(p.xy - (base.xy + wind + curl));
    float rad = base_rad + h * 0.105;
    float mask = smoothstep(rad, rad * 0.15, dist) * smoothstep(-0.4, 1.6, h) * (1.0 - smoothstep(0.65, 1.0, hn));
    if (mask <= 0.001) return 0.0;
    vec3 q = p * vec3(0.75, 0.75, 0.22) - vec3(seconds * 0.45, -seconds * 0.25, seconds * 1.15);
    float n = fbm3d(q);
    return mask * smoothstep(0.24, 0.78, n);
}

void fragment() {
    vec4 surf = texture(surface_buffer, UV);
    int packed = int(round(surf.a));
    int kind = packed & 15;
    if (kind == 0) discard;

    vec3 point = vec3(surf.xy + surface_origin, surf.z);
    vec3 surf_light = texture(light_buffer, UV).rgb;
    float surf_luma = dot(surf_light, vec3(0.299, 0.587, 0.114));

    // Soft 9-tap neighborhood blur over surface_buffer to eliminate per-tile hard fog edges
    vec2 texel = 4.0 / vec2(textureSize(surface_buffer, 0));
    float blur_z = 0.0;
    float open_mask = 0.0;
    for (int oy = -1; oy <= 1; oy++) {
        for (int ox = -1; ox <= 1; ox++) {
            vec4 ns = texture(surface_buffer, clamp(UV + vec2(float(ox), float(oy)) * texel, vec2(0.0), vec2(1.0)));
            int np = int(round(ns.a));
            bool ok = ((np & 15) != 0) && ((np & 16) == 0);
            blur_z += ok ? ns.z : 14.0;
            open_mask += ok ? 1.0 : 0.0;
        }
    }
    blur_z /= 9.0;
    open_mask /= 9.0;
    float height_mask = smoothstep(10.5, 4.5, blur_z) * open_mask;

    // Interleaved gradient noise + golden-ratio temporal jitter to hide raymarch steps
    float ign = fract(52.9829189 * fract(dot(FRAGCOORD.xy, vec2(0.06711056, 0.00583715))));
    float jitter = fract(ign + fract(seconds * 12.732395));

    // Orthographic camera ray moving from surface toward camera: p(s) = point + s * (1, 1, 11)
    const vec3 ray_step_dir = vec3(1.0, 1.0, 11.0);
    vec3 accum = vec3(0.0);
    float trans = 1.0;

    // 1. Depth-aware ground fog + wall-occluded light shafts + 3D dust motes (z in [0, 10.5])
    if (height_mask > 0.005) {
        float s_max = max(0.05, (10.5 - blur_z) / 11.0);
        const int FOG_STEPS = 10;
        float ds = s_max / float(FOG_STEPS);
        vec3 base_fog_col = mix(vec3(0.07, 0.10, 0.17), vec3(0.55, 0.48, 0.44), daylight);
        float sun_shadow_dim = mix(1.0, clamp(surf_luma * 1.25, 0.22, 1.0), daylight);
        float dusk_density_scale = mix(0.52, 0.24, daylight);

        for (int i = 0; i < FOG_STEPS; i++) {
            float s = (float(i) + jitter) * ds;
            vec3 p = point + s * ray_step_dir;
            float contact = smoothstep(0.0, 2.8, p.z - blur_z);
            float h_falloff = exp(-max(0.0, p.z - 0.3) * 0.28);

            // Scrolling 3D curl-like warped FBM
            vec3 warp = vec3(
                sin(p.y * 0.35 + seconds * 0.55),
                cos(p.x * 0.35 - seconds * 0.45),
                sin((p.x + p.y) * 0.25 + seconds * 0.35)
            ) * 0.55;
            vec3 np = p * vec3(0.30, 0.30, 0.14) + warp - vec3(seconds * 0.28, seconds * 0.10, 0.0);
            float n = fbm3d(np);
            float fog_d = smoothstep(0.22, 0.74, n) * contact * h_falloff * height_mask * dusk_density_scale;

            // Per-sample realtime light field + wall-occluded light shafts
            vec3 local_scatter = vec3(0.0);
            float beam_strength = 0.0;
            for (int li = 0; li < light_count; li++) {
                vec4 lp = light_pos[li];
                vec4 lc = light_col[li];
                vec3 dvec = lp.xyz - p;
                vec3 phys = vec3(dvec.xy, dvec.z / 11.0);
                float dist = length(phys);
                float r = max(1.0, lp.w);
                if (dist < r) {
                    float t = dist / r;
                    float w = max(0.0, 1.0 - t * t * t * t);
                    float falloff = (w * w) / (1.0 + 4.0 * t * t);
                    float occ = mix(0.18, 1.0, clamp(surf_luma * 2.4, 0.0, 1.0));
                    local_scatter += lc.rgb * (lc.w * falloff * occ * 0.36);

                    // Downward volumetric light shaft cone below elevated lamps/fire
                    float below = lp.z - p.z;
                    if (below > 0.0 && below < 16.0) {
                        float cone_r = 0.35 + below * 0.16;
                        float radial = smoothstep(cone_r, 0.0, length(dvec.xy));
                        float vert = smoothstep(0.0, 1.8, below) * (1.0 - smoothstep(9.0, 16.0, below));
                        float shaft = radial * vert * occ * lc.w * 0.24;
                        beam_strength += shaft;
                        local_scatter += lc.rgb * shaft * (0.45 + 0.55 * n);
                    }
                }
            }
            // Hue-preserving soft-clip so lamp pools glow with their tint instead of clipping to white
            float sc_max = max(local_scatter.r, max(local_scatter.g, local_scatter.b));
            if (sc_max > 0.001) {
                local_scatter *= (1.0 - exp(-sc_max * 1.25)) / sc_max;
            }

            // 3D dust motes lit inside beams
            vec3 mote_p = p * vec3(2.6, 2.6, 1.0) + vec3(sin(seconds * 0.7 + p.z), cos(seconds * 0.6 + p.x), -seconds * 0.35);
            vec3 cell = floor(mote_p);
            vec3 fcell = fract(mote_p) - 0.5;
            float mh = hash31(cell);
            float mote = 0.0;
            if (mh > 0.86 && beam_strength > 0.02) {
                float md = length(fcell);
                mote = smoothstep(0.28, 0.04, md) * clamp(beam_strength * 4.5, 0.0, 1.0) * contact * height_mask;
            }

            vec3 sample_col = base_fog_col * sun_shadow_dim + local_scatter;
            float step_alpha = clamp(fog_d * ds * 6.5 + beam_strength * ds * 1.8, 0.0, 0.85);
            accum += trans * (sample_col * step_alpha + vec3(1.0, 0.90, 0.65) * mote * 0.95);
            trans *= (1.0 - step_alpha);
            if (trans < 0.04) break;
        }
    }

    // 2. Raymarched self-shadowed volumetric smoke (campfire & chimney plumes, z up to 46)
    float s_smoke_max = max(0.0, (46.0 - point.z) / 11.0);
    if (s_smoke_max > 0.01 && trans > 0.05) {
        const int SMOKE_STEPS = 14;
        float ds = min(s_smoke_max, 3.8) / float(SMOKE_STEPS);
        for (int i = 0; i < SMOKE_STEPS; i++) {
            float s = (float(i) + jitter) * ds;
            vec3 p = point + s * ray_step_dir;
            float contact = smoothstep(0.0, 1.0, p.z - point.z);

            float d_fire = smoke_plume_density(p, fire_pos, 0.45, 25.0);
            float d_chim = smoke_plume_density(p, chimney_pos, 0.55, 26.0);
            float d = (d_fire + d_chim) * contact;
            if (d <= 0.002) continue;

            // Self-shadowing sample toward fire & sky
            float sh_fire = smoke_plume_density(p + vec3(0.0, 0.0, -1.8), fire_pos, 0.45, 25.0);
            float sh_sky = smoke_plume_density(p + vec3(0.6, 0.4, 2.2), chimney_pos, 0.55, 26.0);
            float self_sh = exp(-(sh_fire + sh_sky) * 2.6);

            // Fire rim glow near base of campfire plume + dusk/moon rim on chimney
            float fire_dist = length(vec3(p.xy - fire_pos.xy, (p.z - fire_pos.z) / 9.0));
            float fire_glow = exp(-fire_dist * 0.65) * 2.1;
            vec3 core_col = vec3(0.08, 0.09, 0.12);
            vec3 rim_col = mix(vec3(0.32, 0.38, 0.52), vec3(0.78, 0.64, 0.54), daylight);
            vec3 smoke_col = mix(core_col, rim_col, self_sh * 0.85) + vec3(1.0, 0.44, 0.10) * fire_glow * self_sh;

            float step_a = clamp(d * ds * 4.2, 0.0, 0.90);
            accum += trans * smoke_col * step_a;
            trans *= (1.0 - step_a);
            if (trans < 0.03) break;
        }
    }

    float out_alpha = clamp(1.0 - trans, 0.0, 0.92);
    if (out_alpha <= 0.002) discard;
    COLOR = vec4(accum / out_alpha, out_alpha);
}
