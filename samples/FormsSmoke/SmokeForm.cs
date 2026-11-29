using Majorsilence.Forms;

internal sealed class SmokeForm : Form
{
    private readonly ToolStripMenuItem _file = new ("File");

    public SmokeForm ()
    {
        Text = "Majorsilence.Forms on Wayland";
        ClientSize = new System.Drawing.Size (460, 260);

        var label = new Label { Text = "Hello from Native AOT on Wayland", Left = 20, Top = 50, Width = 400, Height = 28 };
        var box = new TextBox { Left = 20, Top = 90, Width = 400, Height = 30 };
        var button = new Button { Text = "Click me", Left = 20, Top = 135, Width = 120, Height = 36 };
        var check = new CheckBox { Text = "A check box", Left = 160, Top = 140, Width = 200, Height = 28 };
        var clicks = 0;
        button.Click += (_, _) => label.Text = $"Clicked {++clicks} times: \"{box.Text}\"";

        var menu = new MenuStrip ();
        _file.DropDownItems.Add (new ToolStripMenuItem ("Open"));
        _file.DropDownItems.Add (new ToolStripMenuItem ("Save"));
        _file.DropDownItems.Add (new ToolStripMenuItem ("Exit", null, (_, _) => Close ()));
        menu.Items.Add (_file);

        Controls.Add (label);
        Controls.Add (box);
        Controls.Add (button);
        Controls.Add (check);
        Controls.Add (menu);
        Paint += (_, _) => Paints++;
    }

    public int Paints { get; private set; }

    public bool MenuOpened => _file.DropDown.Visible;

    public void ShowMenu () => _file.ShowDropDown ();
}
