
// 
// Gorgon
// Copyright (C) 2025 Michael Winsor
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE
// 
// Created: Sunday, December 30, 2012 10:25:22 AM
// 

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Gorgon.Core;
using Gorgon.Graphics;
using Gorgon.Graphics.Core;
using Gorgon.Graphics.Imaging;
using Gorgon.Math;

namespace Gorgon.Examples;

/// <summary>
/// The asteroid model.
/// </summary>
internal sealed class AsteroidModel
    : IDisposable
{
    private readonly Dictionary<long, int> _cachedSplits = [];
    private readonly List<Vector3> _vertexPosition = [];
    private int _index;

    //The base indices for the icosphere.
    private static readonly List<int[]> _getBaseIndices =
    [
                   [
                       0, 11, 5
                   ],
                   [
                       0, 5, 1
                   ],
                   [
                       0, 1, 7
                   ],
                   [
                       0, 7, 10
                   ],
                   [
                       0, 10, 11
                   ],
                   [
                       1, 5, 9
                   ],
                   [
                       5, 11, 4
                   ],
                   [
                       11, 10, 2
                   ],
                   [
                       10, 7, 6
                   ],
                   [
                       7, 1, 8
                   ],
                   [
                       3, 9, 4
                   ],
                   [
                       3, 4, 2
                   ],
                   [
                       3, 2, 6
                   ],
                   [
                       3, 6, 8
                   ],
                   [
                       3, 8, 9
                   ],
                   [
                       4, 9, 5
                   ],
                   [
                       2, 4, 11
                   ],
                   [
                       6, 2, 10
                   ],
                   [
                       8, 6, 7
                   ],
                   [
                       9, 8, 1
                   ]
               ];

    /// <summary>
    /// Property to return the diameter of the sphere.
    /// </summary>
    public float Diameter
    {
        get;
    }

    /// <summary>
    /// Property to return the texture used for random noise generation in the shader.
    /// </summary>
    public IGorgonTextureView<GorgonTexture> NoiseTexture
    {
        get;
    }

    /// <summary>
    /// Property to return the graphics interface that owns this object.
    /// </summary>
    public GorgonGraphics Graphics
    {
        get;
    }

    /// <summary>
    /// Property to return the vertex buffer.
    /// </summary>
    public GorgonStructuredBufferView VertexBuffer
    {
        get;
        private set;
    }

    /// <summary>
    /// Property to return the index buffer.
    /// </summary>
    public GorgonIndexBuffer IndexBuffer
    {
        get;
        private set;
    }

    /// <summary>
    /// Property to return the index start and count for each level of detail.
    /// </summary>
    /// <remarks>
    /// Each range is inclusive at both ends: the <see cref="GorgonRange{T}.Minimum"/> is the start index, and the <see cref="GorgonRange{T}.Length"/> is the index count. Level 0 is the
    /// least detailed.
    /// </remarks>
    public GorgonRange<int>[] LodIndexRanges
    {
        get;
    } = new GorgonRange<int>[3];

    /// <inheritdoc cref="Asteroids.Dispose(bool)"/>
    private void Dispose(bool disposing)
    {
        if (disposing)
        {
            NoiseTexture.Dispose();
            IndexBuffer.Dispose();
            VertexBuffer.Dispose();
        }
    }

    /// <summary>
    /// Function to add a vertex to the list.
    /// </summary>
    /// <param name="pos">Position of the vertex.</param>
    /// <returns>The new index.</returns>
    private int AddVertex(Vector3 pos)
    {
        _vertexPosition.Add(Vector3.Normalize(pos));
        return _index++;
    }

    /// <summary>
    /// Function to retrieve a list of the base vertices.
    /// </summary>
    /// <returns>A list of vertices that form the base of the icosphere.</returns>
    private void GetBaseVertices()
    {
        float t = (1.0f + 5.0f.Sqrt()) * 0.5f;

        AddVertex(new Vector3(-1.0f, t, 0));
        AddVertex(new Vector3(1.0f, t, 0));
        AddVertex(new Vector3(-1.0f, -t, 0));
        AddVertex(new Vector3(1.0f, -t, 0));
        AddVertex(new Vector3(0, -1.0f, t));
        AddVertex(new Vector3(0, 1.0f, t));
        AddVertex(new Vector3(0, -1.0f, -t));
        AddVertex(new Vector3(0, 1.0f, -t));
        AddVertex(new Vector3(t, 0, -1.0f));
        AddVertex(new Vector3(t, 0, 1.0f));
        AddVertex(new Vector3(-t, 0, -1.0f));
        AddVertex(new Vector3(-t, 0, 1.0f));
    }

    /// <summary>
    /// Function to retrieve the middle point between the two indices.
    /// </summary>
    /// <param name="index1">First index.</param>
    /// <param name="index2">Second index.</param>
    /// <returns>The middle index.</returns>
    private int GetMiddlePoint(int index1, int index2)
    {
        long smallestIndex = index1.Min(index2);
        long largestIndex = index1.Max(index2);
        long key = (smallestIndex << 32) + largestIndex;

        if (_cachedSplits.TryGetValue(key, out int index))
        {
            return index;
        }

        Vector3 vertex1 = _vertexPosition[index1];
        Vector3 vertex2 = _vertexPosition[index2];

        index = AddVertex(new Vector3((vertex1.X + vertex2.X) * 0.5f,
                                      (vertex1.Y + vertex2.Y) * 0.5f,
                                      (vertex1.Z + vertex2.Z) * 0.5f));
        _cachedSplits.Add(key, index);

        return index;
    }

    /// <summary>
    /// Function to create the texture used for simplex noise in the shader.
    /// </summary>
    /// <param name="graphics">The graphics interface to use.</param>
    /// <returns>The texture containing the noise data.</returns>
    private IGorgonTextureView<GorgonTexture> BuildNoiseMaker(GorgonGraphics graphics)
    {
        // Rather than work out noise in the shader for every vertex, every frame, we work it out once here and store it in a 64x64x64 volume texture. The vertex shader looks it up
        // with Load, which reads one texel with no filtering. Each asteroid reads from a different part of the texture, so they all get a different shape.
        IGorgonTextureView<GorgonTexture> result = IGorgonTextureView<GorgonTexture>.Create3DTexture(graphics, "Asteroid Noise", BufferFormat.R32_Float, 64, 64, 64);

        using IGorgonImage image = new GorgonImage(GorgonImageInfo.Create3DImageInfo(result.Texture.Format, result.Texture.Width, result.Texture.Height, result.Texture.Depth));

        for (int z = 0; z < result.Texture.Depth; z++)
        {
            int rowPitch = image.Buffers[0, z].PitchInformation.RowPitch;
            int slicePitch = image.Buffers[0, z].PitchInformation.SlicePitch;

            for (int y = 0; y < result.Texture.Height; y++)
            {
                for (int x = 0; x < result.Texture.Width; x++)
                {
                    ref float pixel = ref image.Buffers[0, z].ImageData.AsRef<float>(y * rowPitch + (x * 4));

                    // We divide by 4 to smooth out the simplex noise between texels.
                    pixel = GorgonRandom.SimplexNoise(new Vector3(x, y, z) / 4.0f);
                }
            }
        }

        GorgonCommandList list = graphics.GetCommandList("Noise texture upload")
                                         .CopyImageToTexture(image, result.Texture);

        graphics.Submit(list);
        graphics.WaitForGpu();

        return result;
    }

    /// <summary>
    /// Function to build the Icosphere. 
    /// </summary>
    /// <param name="graphics">Graphics interface to use.</param>
    /// <param name="tesselation">Tessellation factor for the sphere.</param>
    /// <returns>A tuple containing the vertex buffer and index buffer.</returns>
    private (GorgonStructuredBufferView Vertexbuffer, GorgonIndexBuffer IndexBuffer) BuildSphere(GorgonGraphics graphics, int tesselation)
    {
        GetBaseVertices();
        List<int[]> indices = [.. _getBaseIndices];
        List<int> indexList = [];

        // We keep every level of subdivision in one index buffer, one after another, to use as our levels of detail: 20 triangles at level 0, 80 at level 1 and 320 at level 2.
        //
        // Subdividing only ever adds new vertices to the end of the vertex list, so every level shares the same vertices, and an index means the same vertex at every level. That's
        // why a draw can choose its level with just a start index and an index count. And because the noise is looked up from each vertex's direction, a corner shared by two levels
        // moves to the same place in both, so the lower levels are just coarser versions of the same asteroid.
        indexList.AddRange(indices.SelectMany(x => x));
        LodIndexRanges[0] = new GorgonRange<int>(0, (indices.Count * 3) - 1);

        for (int i = 0; i < tesselation; ++i)
        {
            List<int[]> subIndices = [];

            int lodStart = indexList.Count;

            foreach (int[] index in indices)
            {
                int index0 = GetMiddlePoint(index[0], index[1]);
                int index1 = GetMiddlePoint(index[1], index[2]);
                int index2 = GetMiddlePoint(index[2], index[0]);

                subIndices.Add(
                               [
                                   index[0],
                                   index0,
                                   index2
                               ]);

                subIndices.Add(
                               [
                                   index[1],
                                   index1,
                                   index0
                               ]);

                subIndices.Add(
                               [
                                   index[2],
                                   index2,
                                   index1
                               ]);

                subIndices.Add(
                               [
                                   index0,
                                   index1,
                                   index2
                               ]);                
            }

            indices = subIndices;
            indexList.AddRange(indices.SelectMany(x => x));

            LodIndexRanges[i + 1] = new GorgonRange<int>(lodStart, ((indices.Count * 3) + lodStart) - 1);

            _cachedSplits.Clear();
        }

        // Final list.
        List<GorgonVertexPosColor> vertexList = [];

        for (int i = 0; i < _vertexPosition.Count; i++)
        {
            vertexList.Add(new GorgonVertexPosColor
            {
                Position = new Vector4(_vertexPosition[i], 1.0f),
                Color = GorgonColors.White
            });
        }

        GorgonVertexPosColor[] vertexData = [.. vertexList];
        int[] indexData = [.. indexList];

        GorgonStructuredBufferView vertexBuffer = GorgonStructuredBufferView.CreateStructuredBuffer<GorgonVertexPosColor>(graphics, "Primitive IcoSphere VB", vertexData.Length);
        GorgonIndexBuffer indexBuffer = new(graphics, "Primitive IcoSphere IB", new GorgonIndexBufferInfo(indexData.Length * sizeof(int), true));

        GorgonCommandList list = graphics.GetCommandList("Asteroid Model Upload")
                                         .CopyRange(vertexData, vertexBuffer.Buffer)
                                         .CopyRange(indexData, indexBuffer);
        

        graphics.Submit(list);
        graphics.WaitForGpu();

        return (vertexBuffer, indexBuffer);
    }
    
    /// <inheritdoc/>

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AsteroidModel" /> class.
    /// </summary>
    /// <param name="graphics">Graphics interface to use.</param>
    /// <param name="diameter">Diameter of the sphere</param>
    public AsteroidModel(GorgonGraphics graphics, float diameter)
    {
        Graphics = graphics;
        Diameter = diameter;

        NoiseTexture = BuildNoiseMaker(graphics);
        (VertexBuffer, IndexBuffer) = BuildSphere(graphics, 2);        
    }
}
