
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
// Created: August 3, 2017 12:44:06 PM
// 

using System;
using System.ComponentModel;
using System.Windows.Forms;
using Gorgon.Examples.Properties;
using Gorgon.Graphics;
using Gorgon.Graphics.Core;
using Gorgon.Graphics.Imaging;
using Gorgon.Graphics.Imaging.Codecs;
using Gorgon.UI.WindowsForms;

namespace Gorgon.Examples;

/// <summary>
/// The main application window
/// </summary>
/// <remarks>
/// <para>
/// This simple application will take an input PNG file and run an edge detection filter (sobel) against it and overlay that resulting image on the 
/// source image in another pane. 
/// 
/// This example uses an optimized Sobel edge detection algorithm found at http://homepages.inf.ed.ac.uk/rbf/HIPR2/sobel.htm. 
/// 
/// We begin this example by setting up 
/// </para>
/// </remarks>
public partial class Form
    : System.Windows.Forms.Form
{
    /// <summary>
    /// Property to return the graphics interface for rendering.
    /// </summary>
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public required GraphicsRenderer Renderer
    {
        get;
        init;
    }

    /// <summary>
    /// Handles the Click event of the ButtonImagePath control.
    /// </summary>
    /// <param name="sender">The source of the event.</param>
    /// <param name="e">The <see cref="EventArgs"/> instance containing the event data.</param>
    private void ButtonImagePath_Click(object sender, EventArgs e)
    {
        Cursor.Current = Cursors.WaitCursor;
               
        try
        {            
            if (DialogOpenPng.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            GorgonCodecPng png = new();

            TextImagePath.Text = DialogOpenPng.FileName;
            LabelInstructions.Text = $"Loading '{DialogOpenPng.FileName}'";
            LabelInstructions.Refresh();

            using IGorgonImage image = png.FromFile(DialogOpenPng.FileName);

            Renderer.SetSourceTexture(image);
            Renderer.SobelThickness = TrackThickness.Value;
            Renderer.SobelThreshold = TrackThreshold.Value / 100.0f;

            TrackThreshold.Enabled = TrackThickness.Enabled = true;
            LabelInstructions.Visible = false;
        }
        catch (Exception ex)
        {
            GorgonDialogs.Error(this, ex);
            TrackThreshold.Enabled = TrackThickness.Enabled = false;
            LabelInstructions.Text = "Load an image to apply the Sobel shader.";
            LabelInstructions.Visible = true;
        }
        finally
        {            
            Cursor.Current = Cursors.Default;
        }
    }

    /// <summary>
    /// Function to perform the rendering for the application.
    /// </summary>
    /// <returns><b>true</b> to continue rendering, <b>false</b> to stop.</returns>
    private bool Idle()
    {
        Renderer.Render();

        return true;
    }

    /// <summary>
    /// Handles the ValueChanged event of the TrackThreshold control.
    /// </summary>
    /// <param name="sender">The source of the event.</param>
    /// <param name="e">The <see cref="EventArgs"/> instance containing the event data.</param>
    private void TrackThreshold_ValueChanged(object sender, EventArgs e)
    {
        Renderer.SobelThickness = TrackThickness.Value;
        Renderer.SobelThreshold = TrackThreshold.Value / 100.0f;
    }

    /// <summary>
    /// Raises the <see cref="E:System.Windows.Forms.Form.FormClosing" /> event.
    /// </summary>
    /// <param name="e">A <see cref="FormClosingEventArgs" /> that contains the event data.</param>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);

        GorgonExample.Loop.Stop();
    }

    /// <summary>
    /// Raises the <see cref="E:System.Windows.Forms.Form.Load" /> event.
    /// </summary>
    /// <param name="e">An <see cref="EventArgs" /> that contains the event data.</param>
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);

        Cursor.Current = Cursors.WaitCursor;

        try
        {
            DialogOpenPng.InitialDirectory = GorgonExample.GetResourcePath("Textures").FullName;

            Renderer.SetPanel(PanelDisplay);

            GorgonExample.LoadResources(Renderer.Graphics);            

            GorgonExample.Loop.Run(Idle);
        }
        catch (Exception ex)
        {
            GorgonExample.HandleException(ex);
            Application.Exit();
        }
        finally
        {
            Cursor.Current = Cursors.Default;
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Form"/> class.
    /// </summary>
    public Form() => InitializeComponent();
}
