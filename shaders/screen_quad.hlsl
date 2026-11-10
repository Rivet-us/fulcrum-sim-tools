#include <stereokit.hlsli>

// The sim-tools menu, pinned to the window (MenuScreen): the quad covers the whole window
// whatever the camera does, so nothing the camera does can shake it. Compile with skshaderc
// (README); the .sks beside this file is what loads.

//--name = sim_tools/screen_quad
//--diffuse = white
Texture2D    diffuse   : register(t0);
SamplerState diffuse_s : register(s0);

struct vsIn {
	float4 pos  : SV_Position;
	float3 norm : NORMAL0;
	float2 uv   : TEXCOORD0;
};
struct psIn {
	float4 pos : SV_POSITION;
	float2 uv  : TEXCOORD0;
};

psIn vs(vsIn input) {
	psIn o;
	// Mesh.Quad spans -0.5..0.5: straight onto the whole window, ignoring every matrix.
	o.pos = float4(input.pos.x * 2, input.pos.y * 2, 0.5, 1);
	o.uv  = float2(1 - input.uv.x, input.uv.y);   // Mesh.Quad's u runs right to left as seen
	return o;
}

float4 ps(psIn input) : SV_TARGET {
	return diffuse.Sample(diffuse_s, input.uv);
}
