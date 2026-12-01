using SonicSwitch.Core;

namespace SonicSwitch;

/// <summary>
/// Edits a profile, laid out like the macOS sheet: grouped sections with captions.
/// The password box stays empty: empty means keep the saved one.
/// </summary>
sealed class ProfileEditor : Form
{
    const int FieldWidth = 300;
    readonly TextBox name = Field(), server = Field("vpn.exemple.fr:4433"), username = Field(),
        domain = Field(VpnProfile.DefaultDomain), password = Field();
    readonly CheckBox favorite = Toggle("Favori");
    readonly CheckBox forget = Toggle("Oublier le mot de passe enregistré");
    readonly Label error = Theme.Text("", Theme.Ui(9.5f), Color.Firebrick, 500);
    readonly VpnProfile original;
    readonly Action<VpnProfile, string, bool> save;

    /// <param name="save">Persists the profile and secret; throws to show an error in the sheet.</param>
    public ProfileEditor(VpnProfile profile, bool existing, bool hasPassword, Action<VpnProfile, string, bool> save)
    {
        original = profile;
        this.save = save;
        Text = existing ? "Modifier le VPN" : "Ajouter un VPN";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Theme.Ui(9.5f);
        BackColor = Theme.Window;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(24, 20, 24, 20);

        password.UseSystemPasswordChar = true;
        name.Text = profile.Name; server.Text = profile.Server; username.Text = profile.Username;
        domain.Text = profile.Domain;
        favorite.Checked = profile.Favorite;
        forget.CheckedChanged += (_, _) => password.Enabled = !forget.Checked;

        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, BackColor = Theme.Window };
        stack.Controls.Add(Theme.Text(Text, Theme.Semibold(15)).With(l => l.Margin = new Padding(0, 0, 0, 16)));

        stack.Controls.Add(Section("Connexion",
            Row("Nom affiché", name),
            Row("Serveur", server),
            Caption("Adresse du portail SSL VPN, avec le port s’il n’est pas 443.")));

        var credentials = new List<Control>
        {
            Row("Utilisateur", username),
            Row(hasPassword ? "Nouveau mot de passe" : "Mot de passe", password),
            Caption(hasPassword ? "Laisse ce champ vide pour garder le mot de passe enregistré."
                                : "Facultatif : si tu le renseignes, il sera enregistré dans le Gestionnaire d’identifiants Windows."),
        };
        if (hasPassword) credentials.Add(forget);
        credentials.Add(Row("Domaine", domain));
        stack.Controls.Add(Section("Identifiants", [.. credentials]));

        stack.Controls.Add(Section(null,
            favorite,
            Caption("À la connexion, le mot de passe est transmis à NetExtender (NECLI). Si le serveur demande un code MFA, SonicSwitch te le demande.")));

        error.Margin = new Padding(0, 4, 0, 8);
        stack.Controls.Add(error);

        var import = new LinkLabel { Text = "Importer un raccourci…", AutoSize = true, LinkColor = Theme.Teal, ActiveLinkColor = Theme.TealHover, LinkBehavior = LinkBehavior.HoverUnderline, Anchor = AnchorStyles.Left };
        import.LinkClicked += (_, _) => ImportShortcut();
        var cancel = new PillButton { Text = "Annuler", Width = 100, Height = 32, DialogResult = DialogResult.Cancel };
        var ok = new PillButton { Text = "Enregistrer", Prominent = true, Width = 120, Height = 32, Margin = new Padding(8, 0, 0, 0) };
        ok.Click += (_, _) => Submit();
        AcceptButton = ok; CancelButton = cancel;
        var buttons = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Width = FieldWidth + 196, BackColor = Theme.Window, Margin = new Padding(0, 8, 0, 0) };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.Controls.AddRange([import, cancel, ok]);
        stack.Controls.Add(buttons);
        Controls.Add(stack);
        FormClosed += (_, _) => password.Clear();
    }

    static TextBox Field(string placeholder = "") => new() { Width = FieldWidth, PlaceholderText = placeholder };
    static CheckBox Toggle(string text) => new() { Text = text, AutoSize = true, BackColor = Color.Transparent, Margin = new Padding(0, 4, 0, 6) };
    static Label Caption(string text) => Theme.Text(text, Theme.Ui(8.5f), Theme.Secondary, 460).With(l => l.Margin = new Padding(0, 0, 0, 8));

    static Control Row(string label, Control field)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, BackColor = Color.Transparent, Margin = new Padding(0, 0, 0, 8) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
        row.Controls.Add(Theme.Text(label, Theme.Ui(9.5f)).With(l => l.Margin = new Padding(0, 4, 0, 0)));
        row.Controls.Add(field);
        return row;
    }

    /// <summary>A titled white card, like a SwiftUI grouped form section.</summary>
    static Control Section(string? title, params Control[] items)
    {
        var wrapper = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.Window, Margin = new Padding(0, 0, 0, 14) };
        if (title is not null) wrapper.Controls.Add(Theme.Text(title, Theme.Semibold(9), Theme.Secondary).With(l => l.Margin = new Padding(4, 0, 0, 6)));
        var card = new Card { AutoSize = true, Radius = 10, Padding = new Padding(14, 12, 14, 6), MinimumSize = new Size(FieldWidth + 196, 0) };
        var inner = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Color.Transparent, Dock = DockStyle.Fill };
        inner.Controls.AddRange(items);
        card.Controls.Add(inner);
        wrapper.Controls.Add(card);
        return wrapper;
    }

    /// <summary>Fills the fields from a desktop shortcut that runs <c>NECLI.exe connect -s … -u … -p … -d …</c>.</summary>
    void ImportShortcut()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "Raccourci (*.lnk)|*.lnk", DereferenceLinks = false,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string arguments;
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            arguments = (string)shell.CreateShortcut(dialog.FileName).Arguments;
        }
        catch (Exception e)
        {
            MessageBox.Show(this, "Raccourci illisible : " + e.Message, "Import", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var o = Necli.ParseConnectArguments(arguments);
        if (!o.ContainsKey("s"))
        {
            MessageBox.Show(this, "Ce raccourci ne lance pas NECLI connect avec un serveur (-s).", "Import", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        server.Text = o["s"];
        if (o.TryGetValue("u", out var u)) username.Text = u;
        if (o.TryGetValue("d", out var d)) domain.Text = d;
        if (o.TryGetValue("p", out var p)) { forget.Checked = false; password.Text = p; }
        if (name.Text.Trim().Length == 0) name.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
    }

    void Submit()
    {
        try
        {
            var profile = (original with
            {
                Name = name.Text, Server = server.Text, Username = username.Text,
                Domain = domain.Text, Favorite = favorite.Checked,
            }).Validated();
            save(profile, forget.Checked ? "" : password.Text, forget.Checked);
            DialogResult = DialogResult.OK;
        }
        catch (Exception e) when (e is VpnException or IOException or UnauthorizedAccessException) { error.Text = e.Message; }
    }
}

/// <summary>Asks for an MFA/OTP code requested by NetExtender. Returns null when cancelled.</summary>
sealed class CodePrompt : Form
{
    readonly TextBox code = new() { Width = 260 };

    CodePrompt(string profileName, string prompt)
    {
        Text = "Vérification — " + profileName;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var ok = new Button { Text = "Valider", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Annuler", DialogResult = DialogResult.Cancel, AutoSize = true };
        AcceptButton = ok; CancelButton = cancel;
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange([ok, cancel]);
        layout.Controls.AddRange([new Label { Text = "NetExtender demande : " + prompt, AutoSize = true, MaximumSize = new Size(360, 0) }, code, buttons]);
        Controls.Add(layout);
    }

    public static string? Ask(IWin32Window? owner, string profileName, string prompt)
    {
        using var form = new CodePrompt(profileName, prompt);
        return form.ShowDialog(owner) == DialogResult.OK ? form.code.Text : null;
    }
}
