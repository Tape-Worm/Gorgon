//
// Gorgon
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
// Created: October 22, 2026 3:47:14 PM
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Gorgon.Examples.Properties;
using Gorgon.Graphics;
using Gorgon.Graphics.Core;
using Gorgon.Graphics.Imaging;
using Gorgon.Graphics.Imaging.Codecs;
using Gorgon.Math;
using Gorgon.Timing;
using Gorgon.UI.WindowsForms;

namespace Gorgon.Examples;

/// <summary>
/// This example shows how to do GPU based rendering.
///
/// TODO:
/// </remarks>
internal partial class Program
    : IDisposable
{
    // The application window.
    private readonly Form _window;
    // The graphics interface for the application.
    private readonly GorgonGraphics _graphics;
    // The application swap chain used to display our graphics.
    private readonly GorgonSwapChain _swap;

    /// <summary>
    /// Function to handle idle time for the application.
    /// </summary>
    /// <returns><b>true</b> to continue processing, <b>false</b> to stop.</returns>
    private bool Idle()
    {
        _swap.WaitForFrameLatency();

        GorgonCommandList list = _graphics.GetCommandList("Asteroid List");

        // Set up our rendering commands.
        // The presenter tells the list that our swap chain will be presenting at the end of the command submission.
        list.AddPresenter(_swap)
            .SetRenderTarget(_swap)
            .SetScissorRectangle(new GorgonRectangle(0, 0, _swap.Width, _swap.Height))
            .SetViewport(new GorgonViewport(0, 0, _swap.Width, _swap.Height))
            .ClearRenderTarget(_swap, GorgonColors.CornFlowerBlue);

        GorgonExample.BlitLogo(list);

        _graphics.Submit(list);

        return true;
    }

    /// <summary>
    /// Function to dispose of unmanaged and managed objects.
    /// </summary>
    /// <param name="disposing"><b>true</b> to dispose of both managed and unmanaged objects, <b>false</b> to only dispose unmanaged.</param>
    private void Dispose(bool disposing)
    {
        if (disposing)
        {
            _swap.Dispose();
        }
    }

    /// <summary>
    /// Function called when a key is pressed on the window.
    /// </summary>
    /// <param name="sender">The sender of the event.</param>
    /// <param name="e">The event parameters.</param>
    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            _window.Close();
            return;
        }
    }

    /// <summary>
    /// Function called when a mouse button is pressed on the window.
    /// </summary>
    /// <param name="sender">The sender of the event.</param>
    /// <param name="e">The event parameters.</param>
    private void Window_MouseDown(object? sender, MouseEventArgs e)
    {
    }

    /// <summary>
    /// Function called when the window is resized.
    /// </summary>
    /// <param name="sender">The sender of the event.</param>
    /// <param name="e">The event parameters.</param>
    private void Window_Resize(object? sender, EventArgs e)
    {
        Form? form = (Form?)sender;

        if ((form is null) || (form.WindowState == FormWindowState.Minimized))
        {
            return;
        }

        _swap.Resize(form.ClientSize.Width, form.ClientSize.Height);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Function to begin execution of the application.
    /// </summary>
    public void Run()
    {
        IGorgonImage? image = null;

        try
        {
            GorgonExample.LoadResources(_graphics);
            GorgonExample.EndInit();

            _window.Resize += Window_Resize;
            _window.KeyDown += Window_KeyDown;
            _window.MouseDown += Window_MouseDown;

            GorgonExample.Loop.Run(Idle);

            Application.Run(_window);
        }
        finally
        {
            image?.Dispose();
            _window.MouseDown -= Window_MouseDown;
            _window.KeyDown -= Window_KeyDown;
            _window.Resize -= Window_Resize;
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Program"/> class.
    /// </summary>
    /// <param name="window">The window to render into.</param>
    /// <param name="graphics">The graphics interface to use.</param>
    public Program(Form window, GorgonGraphics graphics)
    {
        _window = window;
        _graphics = graphics;
        _swap = new GorgonSwapChain(graphics, "Indirect Cube SwapChain", _window.Handle, new GorgonSwapChainInfo(_window.ClientSize.Width, _window.ClientSize.Height, BufferFormat.R8G8B8A8_UNorm));
    }

    /// <summary>
    /// The main entry point for the application.
    /// </summary>
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        try
        {
            // Create the main application form.
            FormMain mainForm = GorgonExample.Initialize(ExampleConfig.Default.Resolution, "Asteroids");
            GorgonExample.ResourceBaseDirectory = new DirectoryInfo(Path.GetFullPath(ExampleConfig.Default.ResourceLocation));

            // Create the factory used to create our graphics functionality.
            // This is required to create the primary graphics object used for accessing the GPU.
#if DEBUG
            using GorgonGraphicsFactory factory = new(GorgonGraphicsDebugFlags.SynchronizedCommandQueueValidation
                | GorgonGraphicsDebugFlags.GpuBasedValidation
                | GorgonGraphicsDebugFlags.GpuBasedStateTrackingValidation
                | GorgonGraphicsDebugFlags.ObjectTracking, log: GorgonExample.Log);
#else
            using GorgonGraphicsFactory factory = new(log: GorgonExample.Log);
#endif

            IReadOnlyList<GorgonVideoAdapterInfo> adapters = factory.EnumerateAdapters();

            if (adapters.Count == 0)
            {
                GorgonDialogs.Error(mainForm, "No valid Direct 3D 12 GPU was found on the system. Please see the log for details.");
                return;
            }

            using GorgonGraphics graphics = factory.CreateGraphics(adapters[0]);

            if (!graphics.FormatSupport[BufferFormat.R8G8B8A8_UNorm].IsDisplayFormat)
            {
                GorgonDialogs.Error(mainForm, "We should not see this error.");
                Application.Exit();
                return;
            }

            // We need a depth buffer so the back faces of the cube don't show through the front faces.
            if (!graphics.FormatSupport[BufferFormat.D24_UNorm_S8_UInt].IsDepthStencilFormat)
            {
                GorgonDialogs.Error(mainForm, "A 24 bit depth buffer is required for this example.");
                return;
            }

            using Program program = new(mainForm, graphics);

            program.Run();
        }
        catch (Exception ex)
        {
            GorgonExample.HandleException(ex);
        }
        finally
        {
            GorgonExample.ShutDown();
        }
    }
}
