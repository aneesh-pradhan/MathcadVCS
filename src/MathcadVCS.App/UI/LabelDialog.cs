namespace MathcadVCS.App.UI;

/// <summary>Asks for a version's label and whether to pin it.</summary>
internal sealed class LabelDialog : Form
{
    private readonly TextBox _label = new() { Dock = DockStyle.Top, MaxLength = 200 };
    private readonly CheckBox _pin = new() { Text = "Pin: keep this version forever (cleanup never removes it)", AutoSize = true, Dock = DockStyle.Top };

    public string LabelText => _label.Text.Trim();
    public bool Pinned => _pin.Checked;

    public LabelDialog(string versionDescription, string? label, bool pinned)
    {
        Text = "Label version";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(460, 150);
        Padding = new Padding(12);

        _label.Text = label ?? "";
        // A new label usually marks something worth keeping (a submission, a checkpoint), so pin it by default.
        _pin.Checked = pinned || label is null;

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true };
        buttons.Controls.AddRange([cancel, ok]);
        AcceptButton = ok;
        CancelButton = cancel;

        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8 });
        Controls.Add(_pin);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8 });
        Controls.Add(_label);
        Controls.Add(new Label
        {
            Text = $"Label for {versionDescription} (for example \"Submitted HW3\"). Leave empty to remove it.",
            Dock = DockStyle.Top, AutoSize = false, Height = 36,
        });
        Controls.Add(buttons);
        Shown += (_, _) => { _label.Focus(); _label.SelectAll(); };
    }
}
