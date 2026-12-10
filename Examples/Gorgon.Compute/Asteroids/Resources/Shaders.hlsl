// The render data.
// This must match the RenderData structure in Asteroids.cs byte for byte. Constant buffers are packed in 16 byte rows, and every element of an array starts a new row, which is why
// the lod array uses float4 even though only x (start index) and y (index count) are used.
struct RenderData
{
    float4x4 wvp;
    int vertexBufferHandle;
    int noiseTextureHandle;
    int asteroidFieldHandle;
    int commandsHandle;
    int countersHandle;
    int asteroidCount;
    float time;
    int padding;
    float4 cameraPos;
    float4 planes[6];
    float4 lod[3];    
    float4 nearFarLodTint;
};

struct AsteroidVertex
{
    float4 position : SV_POSITION;
    float4 diffuse : COLOR;
};

struct AsteroidVertexOut
{
    float4 position : SV_POSITION;
    float4 worldPosition : WORLDPOS;
    nointerpolation float4 diffuse : COLOR;
};

struct Asteroid
{
    float3 position;
    float radius;
    float3 spinAxis;
    float spinSpeed;
    float3 shapeOffset;
    float3 colorOffset;
};

// The execute constants set by each command. Gorgon places execute constants in register b0, space1. We only use the first one: the index of the asteroid in the asteroid field.
struct ExecuteConstants
{
    uint4 constants;
};

ConstantBuffer<RenderData> _renderData : register(b0);
ConstantBuffer<ExecuteConstants> _executeConstants : register(b0, space1);

static float4 colors[] = {
    float4(0.25f, 0.25f, 0.25f, 1.0f),
    float4(0.211764f, 0.176470f, 0.152941f, 1.0f),
    float4(0.4f, 0.4f, 0.4f, 1.0f),
};

static float4 lodTints[] = {
    float4(1.0f, 0, 0, 1.0f),
    float4(0, 1.0f, 0, 1.0f),
    float4(0, 0, 1.0f, 1.0f),
};

// Computes the LOD based on the camera position and position of the asteroid.
// The position is in xyz, and the radius of the asteroid is in w. The distance is divided by the radius, so the level depends on how large the asteroid looks, not just how far away
// it is. Level 2 is the most detailed.
uint GetLodLevel(float4 position)
{
    float d = distance(position.xyz, _renderData.cameraPos.xyz) / position.w;

    if (d < _renderData.nearFarLodTint.x)
    {
        return 2;
    }

    if (d < _renderData.nearFarLodTint.y)
    {
        return 1;
    }

    return 0;
}

// Our compute shader, used to write the draw commands into the execute buffer and cull unseen asteroids.
// Each thread handles one asteroid. The thread ID is the index of the asteroid in the asteroid field.
[numthreads(64, 1, 1)]
void CS(uint3 threadID : SV_DispatchThreadID)
{
    // The last thread group can have more threads than there are asteroids left.
    if (threadID.x >= _renderData.asteroidCount)
    {
        return;
    }

    uint slot;

    RWByteAddressBuffer commands = ResourceDescriptorHeap[_renderData.commandsHandle];
    RWByteAddressBuffer counters = ResourceDescriptorHeap[_renderData.countersHandle];
    StructuredBuffer<Asteroid> asteroids = ResourceDescriptorHeap[_renderData.asteroidFieldHandle];
    Asteroid asteroid = asteroids[threadID.x];

    float cullingRadius = asteroid.radius * 1.2f; // 1.2 because our extrusion of some points make the bounds larger.

    // Frustum culling.
    // Each plane faces into the view. The dot product tells us how far in front of the plane the centre of the asteroid is. If the centre is further behind any one plane than the
    // radius of the asteroid, then the whole asteroid is outside the view, and we don't write a command for it.
    for (int i = 0; i < 6; ++i)
    {
        if (dot(_renderData.planes[i].xyz, asteroid.position) + _renderData.planes[i].w < -cullingRadius)
        {
            return;
        }
    }

    // Claim the next free slot in the execute buffer.
    // InterlockedAdd adds 1 to the counter, and gives us the value it had before. Every thread that gets here receives its own slot, so the commands are packed one after another
    // with no gaps, which is what the execute call needs. When the compute shader finishes, the counter holds the number of commands written.
    counters.InterlockedAdd(0, 1, slot);

    uint offset = slot * 24;
    uint lod = GetLodLevel(float4(asteroid.position, asteroid.radius));

    // Write the 24 byte command.
    // The slot is where the command goes. The command itself records which asteroid it draws (the thread ID), as the execute constant, because the visible asteroids are not in
    // order once some are culled.
    // Then the indexed draw arguments: the index count and start index for the level of detail, 1 instance, a base vertex of 0, and a start instance of 0.
    commands.Store(offset, threadID.x);
    commands.Store(offset + 4, uint4(_renderData.lod[lod].y, 1, _renderData.lod[lod].x, 0));
    commands.Store(offset + 20, 0);
}

// Our default vertex shader.
// There is no input layout: the vertex is read straight from the vertex buffer using the vertex ID (vertex pulling), and the asteroid is read from the asteroid field using the
// execute constant that the compute shader wrote into the command.
AsteroidVertexOut VS(uint vertexID : SV_VertexID)
{	
    int colorIndex = 2;
    StructuredBuffer<AsteroidVertex> buffer = ResourceDescriptorHeap[_renderData.vertexBufferHandle];
    StructuredBuffer<Asteroid> asteroids = ResourceDescriptorHeap[_renderData.asteroidFieldHandle];
    Texture3D noise = ResourceDescriptorHeap[_renderData.noiseTextureHandle];
    
    AsteroidVertex vertex = buffer[vertexID];    
    AsteroidVertexOut psOut;
    Asteroid asteroid = asteroids[_executeConstants.constants.x];

    // offset the vertex to make it bumpy.
    // The mesh is a sphere with a radius of 1, so the vertex position is also its direction from the centre. We turn that direction into a texel in the noise texture, add the
    // asteroid's own offset so each asteroid reads a different part of the texture, and push the vertex in or out by up to 20%.
    float4 pos = vertex.position;

    // 0.9 is the frequency for the noise map.
    // 4.0 is the number of texels per unit.
    int4 texel = int4((pos.xyz * 0.9f + 0.9f) * 4.0f + asteroid.shapeOffset, 0);
    float noiseValue = noise.Load(texel).r;
    pos.xyz *= 1 + noiseValue * 0.2f;       

    // pick a random color from the color table.
    // This is a second read from the same noise texture, at a different frequency and offset, so the color patches don't line up with the bumps.
    texel = int4(((pos.xyz * 1.1f + 1.1f) * 4.0f) + asteroid.colorOffset, 0);
    float colorNoiseValue = noise.Load(texel).r;

    if (colorNoiseValue < -0.3f)
    {
        colorIndex = 0;
    }
    
    if (colorNoiseValue > 0.3f)
    {
        colorIndex = 1;
    }

    // The asteroid index is added as a starting angle, so the asteroids don't all start facing the same way.
    float angle = asteroid.spinSpeed * _renderData.time + _executeConstants.constants.x;

    // Rotate using Rodrigues' rotation formula
    // This spins the vertex around the asteroid's spin axis by the angle. The part of the vertex along the axis stays where it is, and the rest moves around the axis in a circle.
    // The axis must be normalized, or the asteroid will grow and shrink as it spins.
    float s, c;
    sincos(angle, s, c);
    pos.xyz = pos.xyz * c + cross(asteroid.spinAxis, pos.xyz) * s + asteroid.spinAxis * dot(asteroid.spinAxis, pos.xyz) * (1.0f - c);    
    // Scale the asteroid to its size, and move it into place in the field.
    pos.xyz = pos.xyz * asteroid.radius + asteroid.position;

    psOut.position = mul(pos, _renderData.wvp);
    psOut.worldPosition = pos;

    if (_renderData.nearFarLodTint.z != 0)
    {
        uint lod = GetLodLevel(float4(asteroid.position.xyz, asteroid.radius));
        psOut.diffuse = lerp(lodTints[lod], saturate(colors[colorIndex] * vertex.diffuse), 0.5f);
    }
    else
    {
        psOut.diffuse = saturate(colors[colorIndex] * vertex.diffuse);
    }

    return psOut;
}

// Our pixel shader that will render the asteroid.
// For the flat shaded look, we light each triangle with a single normal for the whole face. ddx and ddy give us how the world position changes across the triangle, so their cross
// product is the direction the triangle faces. The color is not interpolated (nointerpolation), so the whole triangle gets one color too.
float4 PS(AsteroidVertexOut vertex) : SV_Target
{
    float3 lightDir = float3(-230, -230, 260); 
    float3 faceNormal = normalize(cross(ddx(vertex.worldPosition.xyz), ddy(vertex.worldPosition.xyz)));

    // 0.125 is the ambient light, so the side facing away from the light isn't completely black.
    float3 lightValue = 0.125f +(1.0f - 0.125f) * saturate(dot(faceNormal, -normalize(lightDir)));

    return float4(vertex.diffuse.rgb * lightValue, vertex.diffuse.a);
}