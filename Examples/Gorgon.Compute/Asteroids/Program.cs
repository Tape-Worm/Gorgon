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
using System.Drawing;
using System.IO;
using System.Numerics;
using System.Windows.Forms;
using Gorgon.Graphics;
using Gorgon.Graphics.Core;
using Gorgon.Input;
using Gorgon.Input.Devices;
using Gorgon.Math;
using Gorgon.Timing;
using Gorgon.UI.WindowsForms;
using MouseButtons = Gorgon.Input.Devices.MouseButtons;

namespace Gorgon.Examples;

/// <summary>
/// This example shows how to do GPU driven rendering with the Gorgon core graphics library
/// </summary>
/// <remarks>
/// GPU driven rendering lets the GPU decide what to draw. Instead of the application looping over every object on the CPU, testing whether it can be seen, and issuing a draw call for each one
/// that can, a compute shader does that work on the GPU and writes the draw commands into a buffer. An execute call then draws whatever commands the compute shader wrote. The CPU never knows how
/// many objects are drawn, and it issues the same small number of calls every frame, whether the scene holds a hundred objects or a hundred thousand
///
/// This example flies a camera through a field of asteroids (see <see cref="Asteroids.AsteroidCount"/> for the exact number). It works like this:
///
/// 1. At start up, the application builds the asteroid field once on the CPU. Each asteroid gets a position, a size, an axis and a speed to spin at, and offsets into a noise texture that give it
///    its own shape and colors. The field is uploaded into a structured buffer and is never updated again: the spinning is worked out in the vertex shader from the time
/// 2. Every asteroid uses the same mesh: a sphere built from an icosahedron, subdivided 0, 1 and 2 times. All 3 versions (levels of detail) are stored one after another in a single index buffer,
///    so a draw picks its level with nothing more than a start index and an index count
/// 3. Each frame, a compute shader runs one thread per asteroid. The thread tests the asteroid against the 6 planes of the camera's view (frustum culling) and stops if the asteroid can't be seen.
///    Otherwise it picks a level of detail from the asteroid's distance to the camera, measured relative to its size, so small and distant asteroids use fewer triangles. It then adds a draw
///    command for the asteroid to the execute buffer, using a counter in that buffer to claim the next free slot
/// 4. A single indexed execute call draws the commands. The GPU reads how many commands to run from the counter the compute shader filled in
/// 5. The vertex shader reads its vertices straight from the vertex buffer (vertex pulling), and reads the asteroid it belongs to through an execute constant that the compute shader wrote into each
///    command. It pushes the vertices in and out using the noise texture to make the sphere lumpy, picks a color, spins the asteroid, and moves it into place
/// 6. The pixel shader gives each triangle a single flat color, lit from one direction, for an early 80s computer graphics look
///
/// Controls:
/// - W/S: Move forward/backward
/// - A/D: Move left/right
/// - Q/E: Move up/down
/// - Hold the right mouse button and move the mouse: Pitch up/down and roll left/right
/// - Arrow keys: Roll left/right and pitch up/down
/// - Page Up/Page Down: Turn left/right
/// - F: Freeze the culling. The camera keeps moving, but the asteroids are culled against the view from the moment F was pressed. Turn around to see the asteroids that are not being drawn
/// - T: Tint each level of the LOD a different colour.
/// - Escape: Exit
/// </remarks>
internal partial class Program
{
    private static Asteroids? _asteroids;
    // The window that displays the frames per second.
    private static Form? _window;
    // The timer used to throttle updates to the FPS counter.
    private static readonly GorgonTimer _fpsTimer = new();
    // The primary input interface.
    private static IGorgonInput? _input;
    // Input device interfaces.
    private static IGorgonKeyboard? _keyboard;
    private static IGorgonMouse? _mouse;
    // The buffer used to receive input events from input devices.
    private static GorgonInputEventBuffer? _inputEvents;
    // Camera rotation amount.
    private static Vector3 _cameraRotation;

    /// <summary>
    /// Function to process mouse data.
    /// </summary>
    private static void ProcessMouse()
    {
        if ((_mouse is null) || (_inputEvents is null) || (!_mouse.ParseData(_inputEvents)))
        {
            return;
        }

        if ((_mouse.Buttons & MouseButtons.Button2) != MouseButtons.Button2)
        {
            Cursor.Clip = Rectangle.Empty;
            _mouse.CursorVisible = true;
            return;
        }

        if ((_mouse.Buttons & MouseButtons.Button2) == MouseButtons.Button2)
        {
            GorgonPoint delta = _mouse.DeltaPosition;
            _cameraRotation.X -= delta.Y.Sign();
            _cameraRotation.Z -= delta.X.Sign();
        }
    }

    /// <summary>
    /// Function to process the keyboard commands.
    /// </summary>
    /// <returns>The camera direction.</returns>
    private static Vector3 ProcessKeys()
    {
        Vector3 cameraDir = Vector3.Zero;

        if ((_keyboard is null) || (_inputEvents is null))
        {
            return Vector3.Zero;
        }

        _keyboard.ParseData(_inputEvents);

        if (_keyboard[VirtualKeys.Escape])
        {
            Application.Exit();
            return Vector3.Zero;
        }

        if (_keyboard[VirtualKeys.Left])
        {
            _cameraRotation.Z += 40.0f * GorgonTiming.Delta;
        }
        else if (_keyboard[VirtualKeys.Right])
        {
            _cameraRotation.Z -= 40.0f * GorgonTiming.Delta;
        }
        if (_keyboard[VirtualKeys.Up])
        {
            _cameraRotation.X += 40.0f * GorgonTiming.Delta;
        }
        else if (_keyboard[VirtualKeys.Down])
        {
            _cameraRotation.X -= 40.0f * GorgonTiming.Delta;
        }
        if (_keyboard[VirtualKeys.PageUp])
        {
            _cameraRotation.Y -= 40.0f * GorgonTiming.Delta;
        }
        else if (_keyboard[VirtualKeys.PageDown])
        {
            _cameraRotation.Y += 40.0f * GorgonTiming.Delta;
        }
        if (_keyboard[VirtualKeys.D])
        {
            cameraDir.X = 5.0f * GorgonTiming.Delta;
        }
        else if (_keyboard[VirtualKeys.A])
        {
            cameraDir.X = -5.0f * GorgonTiming.Delta;
        }
        if (_keyboard[VirtualKeys.W])
        {
            cameraDir.Z = 5.0f * GorgonTiming.Delta;
        }
        else if (_keyboard[VirtualKeys.S])
        {
            cameraDir.Z = -5.0f * GorgonTiming.Delta;
        }
        if (_keyboard[VirtualKeys.Q])
        {
            cameraDir.Y = 5.0f * GorgonTiming.Delta;
        }
        else if (_keyboard[VirtualKeys.E])
        {
            cameraDir.Y = -5.0f * GorgonTiming.Delta;
        }

        return cameraDir;
    }

    /// <summary>
    /// Function to update the scene camera.
    /// </summary>
    /// <param name="cameraDir">The direction of the camera.</param>
    private static void UpdateCamera(Vector3 cameraDir)
    {
        Debug.Assert(_asteroids is not null, "No asteroid renderer");

        Quaternion yawPitchRoll = Quaternion.CreateFromYawPitchRoll(_cameraRotation.Y.ToRadians(), _cameraRotation.X.ToRadians(), _cameraRotation.Z.ToRadians());
        Quaternion combined = Quaternion.Concatenate(yawPitchRoll, _asteroids.Camera.Rotation);
        _asteroids.Camera.Rotation = Quaternion.Normalize(combined);

        Matrix4x4 camRotation = Matrix4x4.CreateFromQuaternion(_asteroids.Camera.Rotation);
        Vector3 unitZ = Vector3.UnitZ;
        Vector3 forward = Vector3.Transform(unitZ, camRotation);
        Vector3 right;

        Vector3 unitX = Vector3.UnitX;
        right = Vector3.Transform(unitX, camRotation);
        Vector3 up = Vector3.Cross(forward, right);

        right = Vector3.Multiply(right, cameraDir.X);
        _asteroids.Camera.Position = Vector3.Add(_asteroids.Camera.Position, right);

        forward = Vector3.Multiply(forward, cameraDir.Z);
        _asteroids.Camera.Position = Vector3.Add(_asteroids.Camera.Position, forward);

        up = Vector3.Multiply(up, cameraDir.Y);
        _asteroids.Camera.Position = Vector3.Add(_asteroids.Camera.Position, up);

        // Keep the camera inside the asteroid field.
        if (_asteroids.Camera.Position.X < -Asteroids.RegionSize)
        {
            _asteroids.Camera.Position = new Vector3(-Asteroids.RegionSize, _asteroids.Camera.Position.Y, _asteroids.Camera.Position.Z);
        }

        if (_asteroids.Camera.Position.X > Asteroids.RegionSize)
        {
            _asteroids.Camera.Position = new Vector3(Asteroids.RegionSize, _asteroids.Camera.Position.Y, _asteroids.Camera.Position.Z);
        }

        if (_asteroids.Camera.Position.Y < -Asteroids.RegionSize)
        {
            _asteroids.Camera.Position = new Vector3(_asteroids.Camera.Position.X, -Asteroids.RegionSize, _asteroids.Camera.Position.Z);
        }

        if (_asteroids.Camera.Position.Y > Asteroids.RegionSize)
        {
            _asteroids.Camera.Position = new Vector3(_asteroids.Camera.Position.X, Asteroids.RegionSize, _asteroids.Camera.Position.Z);
        }

        if (_asteroids.Camera.Position.Z > Asteroids.RegionSize)
        {
            _asteroids.Camera.Position = new Vector3(_asteroids.Camera.Position.X, _asteroids.Camera.Position.Y, Asteroids.RegionSize);
        }

        if (_asteroids.Camera.Position.Z < -Asteroids.RegionSize)
        {
            _asteroids.Camera.Position = new Vector3(_asteroids.Camera.Position.X, _asteroids.Camera.Position.Y, -Asteroids.RegionSize);
        }

        _cameraRotation = Vector3.Zero;
    }

    /// <summary>
    /// Function to display the frames per second on the window title bar.
    /// </summary>
    private static void UpdateFpsCounter()
    {
        if ((_window is null) || (_fpsTimer.Milliseconds < 250))
        {
            return;
        }

        _window.Text = $"FPS: {GorgonTiming.AverageFPS:0.0}, Delta: {(GorgonTiming.AverageDelta * 1000):0.000} msec.";

        _fpsTimer.Reset();
    }

    /// <summary>
    /// Function to handle idle time for the application.
    /// </summary>
    /// <returns><b>true</b> to continue processing, <b>false</b> to stop.</returns>
    private static bool Idle()
    {
        Debug.Assert(_input is not null && _inputEvents is not null, "No input interface found.");

        _input.GetInput(InputDeviceType.Keyboard | InputDeviceType.Mouse, _inputEvents);

        Vector3 dir = ProcessKeys();
        ProcessMouse();
        UpdateCamera(dir);

        _asteroids?.Render();
        UpdateFpsCounter();
        return true;
    }

    /// <summary>
    /// Function called when a key is pressed on the window.
    /// </summary>
    /// <param name="sender">The sender of the event.</param>
    /// <param name="e">The event parameters.</param>
    private static void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        Form? window = sender as Form;

        // We use the window's key down event for the freeze toggle, because it fires once per key press. The keyboard state in ProcessKeys tells us the key is held, which would flip the
        // toggle on every frame while the key is down.
        if (_asteroids is not null)
        {
            switch (e.KeyCode)
            {
                case Keys.F:
                    _asteroids.FreezeCulling = !_asteroids.FreezeCulling;
                    break;
                case Keys.T:
                    _asteroids.LodTinting = !_asteroids.LodTinting;
                    break;
            }
        }

        if (e.KeyCode == Keys.Escape)
        {
            window?.Close();
            return;
        }
    }

    /// <summary>
    /// Function called when a mouse button is pressed on the window.
    /// </summary>
    /// <param name="sender">The sender of the event.</param>
    /// <param name="e">The event parameters.</param>
    private static void Window_MouseDown(object? sender, MouseEventArgs e)
    {
        Form? window = (Form?)sender;

        if ((e.Button is not System.Windows.Forms.MouseButtons.Right) || (_mouse is null) || (window is null))
        {
            return;
        }

        _mouse.CursorVisible = false;

        // Capture the cursor so that we can't move it outside the client area.
        Cursor.Clip = window.RectangleToScreen(new Rectangle(window.ClientSize.Width / 2, window.ClientSize.Height / 2, 1, 1));
    }

    /// <summary>
    /// Function called when the window is resized.
    /// </summary>
    /// <param name="sender">The sender of the event.</param>
    /// <param name="e">The event parameters.</param>
    private static void Window_Resize(object? sender, EventArgs e)
    {
        if ((sender is not Form window) || (window.WindowState == FormWindowState.Minimized))
        {
            return;
        }

        _asteroids?.ResizeDisplay(window.ClientSize.Width, window.ClientSize.Height);        
    }

    /// <summary>
    /// The main entry point for the application.
    /// </summary>
    [STAThread]
    private static void Main()
    {
        GorgonGraphicsFactory? factory = null;
        GorgonGraphics? graphics = null;

        ApplicationConfiguration.Initialize();

        // Create the main application form.
        FormMain mainForm = GorgonExample.Initialize(ExampleConfig.Default.Resolution, "Asteroids");
        _window = mainForm;

        try
        {
            GorgonExample.ResourceBaseDirectory = new DirectoryInfo(Path.GetFullPath(ExampleConfig.Default.ResourceLocation));

            // Create the factory used to create our graphics functionality.
            // This is required to create the primary graphics object used for accessing the GPU.
#if DEBUG
            factory = new(GorgonGraphicsDebugFlags.SynchronizedCommandQueueValidation
                | GorgonGraphicsDebugFlags.GpuBasedValidation
                | GorgonGraphicsDebugFlags.GpuBasedStateTrackingValidation
                | GorgonGraphicsDebugFlags.ObjectTracking, log: GorgonExample.Log);
#else
            factory = new(log: GorgonExample.Log);
#endif

            IReadOnlyList<GorgonVideoAdapterInfo> adapters = factory.EnumerateAdapters();

            if (adapters.Count == 0)
            {
                GorgonDialogs.Error(mainForm, "No valid Direct 3D 12 GPU was found on the system. Please see the log for details.");
                Application.Exit();
                return;
            }

            graphics = factory.CreateGraphics(adapters[0]);

            if (!graphics.FormatSupport[BufferFormat.R8G8B8A8_UNorm].IsDisplayFormat)
            {
                GorgonDialogs.Error(mainForm, "We should not see this error.");
                Application.Exit();
                return;
            }

            // We need a depth buffer so asteroids further away don't show through the ones in front of them.
            if (!graphics.FormatSupport[BufferFormat.D24_UNorm_S8_UInt].IsDepthStencilFormat)
            {
                GorgonDialogs.Error(mainForm, "A 24 bit depth buffer is required for this example.");
                Application.Exit();
                return;
            }

            _asteroids = Asteroids.Create(graphics, mainForm);

            GorgonExample.LoadResources(graphics);
            GorgonExample.EndInit();

            mainForm.Resize += Window_Resize;
            mainForm.KeyDown += Window_KeyDown;
            mainForm.MouseDown += Window_MouseDown;

            // The keyboard and mouse are read through Gorgon's input library, which gives us the mouse movement even when the cursor is held in place while looking around.
            _inputEvents = new GorgonInputEventBuffer();
            _input = GorgonInput.CreateInput(InputFlags.KeyboardAndMouse, GorgonExample.Log);
            _keyboard = new GorgonKeyboard();
            _mouse = new GorgonMouse();

            GorgonExample.Loop.RunWithWindow(Idle, mainForm);
        }
        catch (Exception ex)
        {
            GorgonExample.HandleException(ex);
        }
        finally
        {
            mainForm.MouseDown -= Window_MouseDown;
            mainForm.KeyDown -= Window_KeyDown;
            mainForm.Resize -= Window_Resize;

            _inputEvents?.Dispose();
            _input?.Dispose();
            
            _asteroids?.Dispose();
            GorgonExample.UnloadResources();
            graphics?.Dispose();
            factory?.Dispose();
            GorgonExample.ShutDown();
        }
    }
}
