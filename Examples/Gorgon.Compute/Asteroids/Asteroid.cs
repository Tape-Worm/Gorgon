// Gorgon.
// Copyright (C) 2026 Michael Winsor
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.
// 
// Created: December 8, 2026 1:29:13 PM
//

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Gorgon.Examples;

/// <summary>
/// The information used to represent an asteroid.
/// </summary>
/// <remarks>
/// This is the layout of each element in the asteroid field buffer, and must match the Asteroid structure in the shader. It is 56 bytes.
/// </remarks>
/// <param name="Position">The position of the asteroid.</param>
/// <param name="Radius">The radius of the asteroid.</param>
/// <param name="SpinAxis">The axis the asteroid rotates around. This must be normalized.</param>
/// <param name="SpinSpeed">The speed of rotation.</param>
/// <param name="ShapeOffset">The offset into the noise data for shape look up.</param>
/// <param name="ColorOffset">The offset into the noise data for color look up.</param>
[StructLayout(LayoutKind.Sequential)]
internal record struct Asteroid(Vector3 Position, float Radius, Vector3 SpinAxis, float SpinSpeed, Vector3 ShapeOffset, Vector3 ColorOffset)
{
    /// <summary>
    /// The size of the data structure, in bytes.
    /// </summary>
    public static readonly int SizeInBytes = Unsafe.SizeOf<Asteroid>();

    /// <summary>
    /// The position of the asteroid.
    /// </summary>
    public Vector3 Position = Position;
    /// <summary>
    /// The radius of the asteroid.
    /// </summary>
    public float Radius = Radius;
    /// <summary>
    /// The axis the asteroid rotates around. This must be normalized.
    /// </summary>
    public Vector3 SpinAxis = SpinAxis;
    /// <summary>
    /// The speed of rotation.
    /// </summary>
    public float SpinSpeed = SpinSpeed;
    /// <summary>
    /// The offset into the noise data for shape look up.
    /// </summary>
    public Vector3 ShapeOffset = ShapeOffset;
    /// <summary>
    /// The offset into the noise data for color look up.
    /// </summary>
    public Vector3 ColorOffset = ColorOffset;    
}
