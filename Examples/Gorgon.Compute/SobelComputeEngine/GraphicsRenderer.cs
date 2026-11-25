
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
// Created: August 3, 2017 10:43:33 PM
// 

using System;
using System.Numerics;
using System.Windows.Forms;
using Gorgon.Examples.Properties;
using Gorgon.Graphics;
using Gorgon.Graphics.Core;
using Gorgon.Graphics.Imaging;

namespace Gorgon.Examples;

/// <summary>
/// This is used to render our image data for the application
/// </summary>
public class GraphicsRenderer : IDisposable
{
    /// <summary>
    /// The data to send to the compute shader.
    /// </summary>
    private struct SobelData
    {
        /// <summary>
        /// The handle to the source texture view.
        /// </summary>
        public int InputTextureHandle;
        /// <summary>
        /// The handle to the destination texture read/write view.
        /// </summary>
        public int OutputTextureHandle;
        /// <summary>
        /// The width of the texture.
        /// </summary>
        public int TextureWidth;
        /// <summary>
        /// The height of the texture.
        /// </summary>
        public int TextureHeight;
        /// <summary>
        /// The thickness for the sobel lines.
        /// </summary>
        public int Thickness;
        /// <summary>
        /// The threshold value to determine what is a line, and what is not.
        /// </summary>
        public float Threshold;
    }

    // The panel that we are rendering into.
    private Panel? _owner;

    // The factory used to create compute pipeline state objects.
    private readonly GorgonComputePsoFactory _computePsoFactory;

    // The source texture that is filtered through the shader.
    private IGorgonTextureView<GorgonTexture>? _sourceTexture;

    // The texture that will receive the final output.
    private GorgonTexture? _outputTexture;

    // The view that allows reading from the pixel shader.
    private IGorgonTextureView<GorgonTexture>? _outputRo;

    // The view that allows writing from the compute shader.
    private GorgonTextureRwView? _outputRw;

    // The swap chain used to render our data.
    private GorgonSwapChain? _swapChain;

    // The data used to update the texture in the compute shader.
    private SobelData _sobelData;

    // The call used to execute the compute shader.
    private readonly GorgonDispatchCall _dispatchCall;

    /// <summary>
    /// Property to set or return the thickness of the sobel line.
    /// </summary>
    public int SobelThickness
    {
        get => _sobelData.Thickness;
        set => _sobelData.Thickness = value;
    }

    /// <summary>
    /// Property to set or return the threshold for the sobel logic.
    /// </summary>
    public float SobelThreshold
    {
        get => _sobelData.Threshold;
        set => _sobelData.Threshold = value;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsRenderer"/> class.
    /// </summary>
    /// <param name="graphics">The graphics interface to use.</param>
    public GraphicsRenderer(GorgonGraphics graphics)
    {
        Graphics = graphics;
        _computePsoFactory = new GorgonComputePsoFactory(Graphics);

        using GorgonShaderCompiler compiler = new(Graphics);
        GorgonShader shader = compiler.Compile(Resources.ComputeShader, "SobelCS", ShaderType.ComputeShader, flags: Graphics.IsInDebugMode ? CompileFlags.Debug : CompileFlags.OptimizationLevel3);
        GorgonComputePso pso = _computePsoFactory.CreateOrGetPso("SobelPso", shader);

        _dispatchCall = new GorgonDispatchCall(pso, 1, 1, 1);
    }

    /// <summary>
    /// Property to return the graphics interface for the application.
    /// </summary>
    public GorgonGraphics Graphics
    {
        get;
    }

    /// <summary>
    /// Function called when the panel is resized.
    /// </summary>
    /// <param name="sender">The sender of the event.</param>
    /// <param name="e">The event parameters.</param>
    private void Panel_Resize(object? sender, EventArgs e)
    {
        if ((_swapChain is null) || (sender is not Panel panel))
        {
            return;
        }

        _swapChain.Resize(panel.Width, panel.Height);
    }

    /// <summary>
    /// Function to render the data to the panel assigned in the <see cref="SetPanel"/> method.
    /// </summary>
    public void Render()
    {
        if ((_swapChain is null) || (_sourceTexture is null) || (_outputRo is null) || (_outputRw is null))
        {
            return;
        }

        // Get aspect ratio.
        Vector2 scale = new((_swapChain.Width * 0.5f) / _sourceTexture.Texture.Width, (float)_swapChain.Height / _sourceTexture.Texture.Height);

        // Only scale on a single axis if we don't have a 1:1 aspect ratio.
        if (scale.Y > scale.X)
        {
            scale.Y = scale.X;
        }
        else
        {
            scale.X = scale.Y;
        }

        // Scale the image.
        GorgonPoint size = new((int)(scale.X * _sourceTexture.Texture.Width), (int)(scale.Y * _sourceTexture.Texture.Height));

        // Find the positions.
        GorgonRectangle sourceBounds = new((_swapChain.Width / 4) - (size.X / 2), ((_swapChain.Height / 2) - (size.Y / 2)), size.X, size.Y);
        GorgonRectangle destBounds = new((_swapChain.Width - (_swapChain.Width / 4)) - (size.X / 2), ((_swapChain.Height / 2) - (size.Y / 2)), size.X, size.Y);

        GorgonCommandList list = Graphics.GetCommandList("Sobel Command List")
                                         .AddPresenter(_swapChain)
                                         .SetScissorRectangle(new GorgonRectangle(0, 0, _swapChain.Width, _swapChain.Height))
                                         .SetViewport(new GorgonViewport(0, 0, _swapChain.Width, _swapChain.Height))
                                         .ClearRenderTarget(_swapChain, GorgonColors.CornFlowerBlue)
                                         .SetRenderTarget(_swapChain);

        list.WriteConstant(0, _sobelData)
            .Dispatch(_dispatchCall);

        GorgonExample.Blitter?.Blit(list, _sourceTexture, sourceBounds);

        GorgonExample.Blitter?.Blit(list, _outputRo, destBounds);

        Graphics.Submit(list);
    }

    /// <summary>
    /// Function to copy the image into the source texture.
    /// </summary>
    /// <param name="image">The image to copy into the texture.</param>
    public void SetSourceTexture(IGorgonImage image)
    {
        _outputRo?.Dispose();
        _outputRw?.Dispose();
        _outputTexture?.Dispose();
        _sourceTexture?.Dispose();

        _sourceTexture = IGorgonTextureView<GorgonTexture>.CreateTexture(Graphics, "Source Texture", image);
        _outputTexture = new GorgonTexture(Graphics, "Output Texture", new GorgonTextureInfo(_sourceTexture.Texture)
        {
            HasReadWriteAccess = true
        });

        _outputRo = _outputTexture.GetTextureView();
        _outputRw = _outputTexture.GetTextureReadWriteView();

        _sobelData = new SobelData()
        {
            InputTextureHandle = _sourceTexture.GetViewHandle(),
            OutputTextureHandle = _outputRw.GetViewHandle(),
            TextureWidth = _sourceTexture.Texture.Width,
            TextureHeight = _sourceTexture.Texture.Height
        };

        _dispatchCall.ThreadXGroupCount = (_sobelData.TextureWidth + 31) / 32;
        _dispatchCall.ThreadYGroupCount = (_sobelData.TextureHeight + 31) / 32;
        _dispatchCall.AssignTexture(new GorgonUsedTexture(_outputRw, ShaderStage.Compute));
    }

    /// <summary>
    /// Function to assign rendering to a win forms panel.
    /// </summary>
    /// <param name="panel">The panel to use.</param>
    public void SetPanel(Panel panel)
    {
        if (panel is null)
        {
            throw new ArgumentNullException(nameof(panel));
        }

        _owner = panel;
        _swapChain?.Dispose();
        _swapChain = new GorgonSwapChain(Graphics, "Sobel Swapchain", _owner.Handle, new GorgonSwapChainInfo(_owner.ClientSize.Width, _owner.ClientSize.Height, BufferFormat.R8G8B8A8_UNorm));
        _owner.Resize += Panel_Resize;        
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
        _owner?.Resize -= Panel_Resize;
        _outputRo?.Dispose();
        _outputRw?.Dispose();
        _outputTexture?.Dispose();
        _sourceTexture?.Dispose();
        _swapChain?.Dispose();
        _computePsoFactory.Dispose();
    }
}
