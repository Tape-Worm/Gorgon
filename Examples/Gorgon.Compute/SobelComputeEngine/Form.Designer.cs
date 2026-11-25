using System.ComponentModel;
using System.Windows.Forms;

namespace Gorgon.Examples;

partial class Form
{
    /// <summary>
    /// Required designer variable.
    /// </summary>
    private IContainer components = null;

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && (components != null))
        {
            components.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>
    /// Required method for Designer support - do not modify
    /// the contents of this method with the code editor.
    /// </summary>
    private void InitializeComponent()
    {
        components = new Container();
        ComponentResourceManager resources = new ComponentResourceManager(typeof(Form));
        label1 = new Label();
        TextImagePath = new TextBox();
        ButtonImagePath = new Button();
        PanelDisplay = new Panel();
        LabelInstructions = new Label();
        DialogOpenPng = new OpenFileDialog();
        TrackThreshold = new TrackBar();
        TrackThickness = new TrackBar();
        label2 = new Label();
        label3 = new Label();
        TableControls = new TableLayoutPanel();
        TableSliders = new TableLayoutPanel();
        Tips = new ToolTip(components);
        panel1 = new Panel();
        PanelDisplay.SuspendLayout();
        ((ISupportInitialize)TrackThreshold).BeginInit();
        ((ISupportInitialize)TrackThickness).BeginInit();
        TableControls.SuspendLayout();
        TableSliders.SuspendLayout();
        panel1.SuspendLayout();
        SuspendLayout();
        // 
        // label1
        // 
        label1.Anchor = AnchorStyles.Left;
        label1.AutoSize = true;
        label1.Location = new System.Drawing.Point(3, 9);
        label1.Name = "label1";
        label1.Size = new System.Drawing.Size(70, 15);
        label1.TabIndex = 0;
        label1.Text = "Image Path:";
        label1.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
        // 
        // TextImagePath
        // 
        TextImagePath.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        TextImagePath.BorderStyle = BorderStyle.FixedSingle;
        TextImagePath.Location = new System.Drawing.Point(79, 5);
        TextImagePath.Name = "TextImagePath";
        TextImagePath.ReadOnly = true;
        TextImagePath.Size = new System.Drawing.Size(1164, 23);
        TextImagePath.TabIndex = 1;
        // 
        // ButtonImagePath
        // 
        ButtonImagePath.Anchor = AnchorStyles.None;
        ButtonImagePath.AutoSize = true;
        ButtonImagePath.Image = Properties.Resources.image_22x22;
        ButtonImagePath.Location = new System.Drawing.Point(1249, 3);
        ButtonImagePath.Name = "ButtonImagePath";
        ButtonImagePath.Size = new System.Drawing.Size(26, 28);
        ButtonImagePath.TabIndex = 2;
        Tips.SetToolTip(ButtonImagePath, "Loads an image for processing.");
        ButtonImagePath.UseVisualStyleBackColor = true;
        ButtonImagePath.Click += ButtonImagePath_Click;
        // 
        // PanelDisplay
        // 
        PanelDisplay.BackColor = System.Drawing.Color.White;
        PanelDisplay.Controls.Add(LabelInstructions);
        PanelDisplay.Dock = DockStyle.Fill;
        PanelDisplay.Location = new System.Drawing.Point(1, 1);
        PanelDisplay.Name = "PanelDisplay";
        PanelDisplay.Size = new System.Drawing.Size(1278, 760);
        PanelDisplay.TabIndex = 3;
        // 
        // LabelInstructions
        // 
        LabelInstructions.Dock = DockStyle.Fill;
        LabelInstructions.Location = new System.Drawing.Point(0, 0);
        LabelInstructions.Name = "LabelInstructions";
        LabelInstructions.Size = new System.Drawing.Size(1278, 760);
        LabelInstructions.TabIndex = 0;
        LabelInstructions.Text = "Load an image to apply the Sobel shader.";
        LabelInstructions.TextAlign = System.Drawing.ContentAlignment.MiddleCenter;
        // 
        // DialogOpenPng
        // 
        DialogOpenPng.Filter = "Portable Network Graphics File (*.png)|*.png";
        DialogOpenPng.Title = "Load a PNG file as a texture";
        // 
        // TrackThreshold
        // 
        TrackThreshold.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        TrackThreshold.AutoSize = false;
        TrackThreshold.Enabled = false;
        TrackThreshold.Location = new System.Drawing.Point(72, 3);
        TrackThreshold.Maximum = 90;
        TrackThreshold.MaximumSize = new System.Drawing.Size(289, 26);
        TrackThreshold.Minimum = 1;
        TrackThreshold.Name = "TrackThreshold";
        TrackThreshold.Size = new System.Drawing.Size(289, 26);
        TrackThreshold.TabIndex = 4;
        TrackThreshold.TickFrequency = 10;
        TrackThreshold.TickStyle = TickStyle.None;
        TrackThreshold.Value = 25;
        TrackThreshold.ValueChanged += TrackThreshold_ValueChanged;
        // 
        // TrackThickness
        // 
        TrackThickness.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        TrackThickness.AutoSize = false;
        TrackThickness.Enabled = false;
        TrackThickness.LargeChange = 1;
        TrackThickness.Location = new System.Drawing.Point(435, 3);
        TrackThickness.Maximum = 5;
        TrackThickness.MaximumSize = new System.Drawing.Size(289, 26);
        TrackThickness.Minimum = 1;
        TrackThickness.Name = "TrackThickness";
        TrackThickness.Size = new System.Drawing.Size(289, 26);
        TrackThickness.TabIndex = 5;
        TrackThickness.TickStyle = TickStyle.None;
        TrackThickness.Value = 1;
        TrackThickness.ValueChanged += TrackThreshold_ValueChanged;
        // 
        // label2
        // 
        label2.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        label2.AutoSize = true;
        label2.Location = new System.Drawing.Point(3, 3);
        label2.Margin = new Padding(3, 3, 3, 0);
        label2.Name = "label2";
        label2.Size = new System.Drawing.Size(63, 15);
        label2.TabIndex = 6;
        label2.Text = "Threshold:";
        // 
        // label3
        // 
        label3.AutoSize = true;
        label3.Location = new System.Drawing.Point(367, 3);
        label3.Margin = new Padding(3, 3, 3, 0);
        label3.Name = "label3";
        label3.Size = new System.Drawing.Size(62, 15);
        label3.TabIndex = 7;
        label3.Text = "Thickness:";
        // 
        // TableControls
        // 
        TableControls.AutoSize = true;
        TableControls.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        TableControls.ColumnCount = 3;
        TableControls.ColumnStyles.Add(new ColumnStyle());
        TableControls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        TableControls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 32F));
        TableControls.Controls.Add(label1, 0, 0);
        TableControls.Controls.Add(TextImagePath, 1, 0);
        TableControls.Controls.Add(ButtonImagePath, 2, 0);
        TableControls.Dock = DockStyle.Top;
        TableControls.Location = new System.Drawing.Point(1, 1);
        TableControls.Margin = new Padding(0);
        TableControls.Name = "TableControls";
        TableControls.RowCount = 2;
        TableControls.RowStyles.Add(new RowStyle());
        TableControls.RowStyles.Add(new RowStyle());
        TableControls.Size = new System.Drawing.Size(1278, 34);
        TableControls.TabIndex = 8;
        // 
        // TableSliders
        // 
        TableSliders.Anchor = AnchorStyles.Top;
        TableSliders.AutoSize = true;
        TableSliders.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        TableSliders.ColumnCount = 4;
        TableSliders.ColumnStyles.Add(new ColumnStyle());
        TableSliders.ColumnStyles.Add(new ColumnStyle());
        TableSliders.ColumnStyles.Add(new ColumnStyle());
        TableSliders.ColumnStyles.Add(new ColumnStyle());
        TableSliders.Controls.Add(label2, 0, 0);
        TableSliders.Controls.Add(TrackThreshold, 1, 0);
        TableSliders.Controls.Add(TrackThickness, 3, 0);
        TableSliders.Controls.Add(label3, 2, 0);
        TableSliders.Location = new System.Drawing.Point(285, 3);
        TableSliders.Name = "TableSliders";
        TableSliders.RowCount = 1;
        TableSliders.RowStyles.Add(new RowStyle());
        TableSliders.Size = new System.Drawing.Size(727, 32);
        TableSliders.TabIndex = 0;
        // 
        // Tips
        // 
        Tips.ToolTipIcon = ToolTipIcon.Info;
        Tips.ToolTipTitle = "Info";
        // 
        // panel1
        // 
        panel1.AutoSize = true;
        panel1.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        panel1.Controls.Add(TableSliders);
        panel1.Dock = DockStyle.Bottom;
        panel1.Location = new System.Drawing.Point(1, 761);
        panel1.Name = "panel1";
        panel1.Padding = new Padding(0, 3, 0, 0);
        panel1.Size = new System.Drawing.Size(1278, 38);
        panel1.TabIndex = 1;
        // 
        // Form
        // 
        AutoScaleDimensions = new System.Drawing.SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new System.Drawing.Size(1280, 800);
        Controls.Add(TableControls);
        Controls.Add(PanelDisplay);
        Controls.Add(panel1);
        Icon = (System.Drawing.Icon)resources.GetObject("$this.Icon");
        Margin = new Padding(2);
        MinimumSize = new System.Drawing.Size(800, 256);
        Name = "Form";
        Padding = new Padding(1);
        StartPosition = FormStartPosition.CenterScreen;
        Text = "Sobel Shader - Compute Engine";
        PanelDisplay.ResumeLayout(false);
        ((ISupportInitialize)TrackThreshold).EndInit();
        ((ISupportInitialize)TrackThickness).EndInit();
        TableControls.ResumeLayout(false);
        TableControls.PerformLayout();
        TableSliders.ResumeLayout(false);
        TableSliders.PerformLayout();
        panel1.ResumeLayout(false);
        panel1.PerformLayout();
        ResumeLayout(false);
        PerformLayout();

    }


    private TextBox TextImagePath;
    private Label label1;
    private Button ButtonImagePath;
    private Panel PanelDisplay;
    private OpenFileDialog DialogOpenPng;
    private Label label3;
    private Label label2;
    private TrackBar TrackThickness;
    private TrackBar TrackThreshold;
    private TableLayoutPanel TableControls;
    private TableLayoutPanel TableSliders;
    private Label LabelInstructions;
    private ToolTip Tips;
    private Panel panel1;
}

