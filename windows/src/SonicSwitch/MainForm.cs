using SonicSwitch.Core;

namespace SonicSwitch;

/// <summary>Same layout as the macOS window: sidebar of profiles, detail pane with status bar and connect button.</summary>
sealed class MainForm : Form
{
    readonly ProfileStore store = new();
    readonly PasswordVault vault = new();
    readonly NecliTransport transport = new();
    readonly VpnConnector connector;
    readonly List<VpnProfile> profiles = [];
    readonly HashSet<Guid> savedPasswords = [];
    bool ready;

    readonly TextBox search = new() { PlaceholderText = "Rechercher un VPN", Dock = DockStyle.Fill, Margin = new Padding(12, 0, 12, 8) };
    readonly ListBox list = new()
    {
        Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None,
        DrawMode = DrawMode.OwnerDrawFixed, BackColor = Theme.Sidebar, Margin = new Padding(8, 0, 8, 0),
    };
    readonly PillButton add = new() { Text = "Ajouter un VPN", Glyph = Theme.Add, Dock = DockStyle.Top, Height = 36 };
    readonly TableLayoutPanel content = new() { ColumnCount = 1, Dock = DockStyle.Top, AutoSize = true, BackColor = Color.Transparent };
    readonly Panel detail = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(30), BackColor = Theme.Window };
    readonly NotifyIcon tray = new() { Icon = SystemIcons.Shield, Text = "SonicSwitch", Visible = true };
    readonly System.Windows.Forms.Timer poll = new() { Interval = 3000 };
    readonly ToolTip tips = new();

    CancellationTokenSource? operation;
    VpnState state = VpnState.Unknown;
    string? message, monitoringError, notice;
    Guid? selectedId;
    string renderedKey = "";
    bool quitting, refreshing;

    bool Busy => operation is not null;
    VpnProfile? Selected => profiles.FirstOrDefault(p => p.Id == selectedId);
    VpnProfile? ActiveProfile => state == VpnState.Connected ? profiles.FirstOrDefault(p => p.Id == connector.ActiveProfile) : null;
    bool IsConnected(VpnProfile p) => monitoringError is null && state == VpnState.Connected && connector.ActiveProfile == p.Id;

    public MainForm()
    {
        connector = new VpnConnector(transport);
        Text = "SonicSwitch";
        Icon = SystemIcons.Shield;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Theme.Ui(9.5f);
        ClientSize = new Size(920, 680);
        MinimumSize = new Size(820, 560);
        BackColor = Theme.Window;
        KeyPreview = true;

        list.ItemHeight = LogicalToDeviceUnits(52);
        list.DrawItem += DrawProfile;
        list.SelectedIndexChanged += (_, _) => { selectedId = (list.SelectedItem as VpnProfile)?.Id; Render(); };
        list.DoubleClick += (_, _) => Edit(Selected);
        search.TextChanged += (_, _) => Reload();
        add.Click += (_, _) => Edit(null);

        var header = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(16, 18, 16, 16), BackColor = Color.Transparent, WrapContents = false };
        var titles = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Color.Transparent, Margin = new Padding(8, 0, 0, 0) };
        titles.Controls.Add(Theme.Text("SonicSwitch", Theme.Semibold(11)));
        titles.Controls.Add(Theme.Text("Tes VPN, au même endroit", Theme.Ui(8.5f), Theme.Secondary));
        header.Controls.Add(Theme.Glyph(Theme.Shield, 20, Theme.Teal));
        header.Controls.Add(titles);

        var import = new LinkLabel
        {
            Text = "Importer les profils NetExtender", AutoSize = false, Dock = DockStyle.Top, Height = 26,
            TextAlign = ContentAlignment.MiddleCenter, Font = Theme.Ui(8.5f), LinkColor = Theme.Secondary,
            ActiveLinkColor = Theme.Teal, LinkBehavior = LinkBehavior.HoverUnderline,
        };
        import.LinkClicked += async (_, _) => await ImportAsync(showResult: true);
        var bottom = new Panel { Dock = DockStyle.Fill, Height = 80, Padding = new Padding(12), BackColor = Color.Transparent };
        bottom.Controls.Add(import);
        bottom.Controls.Add(add);

        var sidebar = new TableLayoutPanel { Dock = DockStyle.Left, Width = 270, ColumnCount = 1, RowCount = 4, BackColor = Theme.Sidebar };
        sidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        sidebar.Controls.AddRange([header, search, list, bottom]);

        detail.Controls.Add(content);
        Controls.Add(detail);
        Controls.Add(sidebar);

        tray.ContextMenuStrip = new ContextMenuStrip();
        tray.ContextMenuStrip.Opening += (_, _) => BuildTrayMenu();
        tray.DoubleClick += (_, _) => ShowWindow();
        poll.Tick += async (_, _) => await RefreshAsync();

        Load += async (_, _) =>
        {
            try
            {
                var firstRun = !File.Exists(store.FilePath);
                profiles.AddRange(store.Load());
                foreach (var p in profiles.Where(p => vault.Contains(p.Id))) savedPasswords.Add(p.Id);
                ready = true;
                if (firstRun) await ImportAsync(showResult: false);
            }
            catch (Exception e) { message = "Impossible de lire les profils. Les données existantes sont conservées. " + e.Message; }
            selectedId = VpnProfile.Sorted(profiles).FirstOrDefault()?.Id;
            Reload();
            await RefreshAsync();
            poll.Start();
        };
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Ctrl+Entrée, like ⌘↩ on macOS.
        if (keyData == (Keys.Control | Keys.Enter) && Selected is { } p) { _ = ConnectAsync(p); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // Closing the window keeps the tray menu. Quitting keeps the tunnel active.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        tray.Visible = false;
        base.OnFormClosing(e);
    }

    void ShowWindow() { Show(); WindowState = FormWindowState.Normal; Activate(); }

    void OpenNetExtender()
    {
        try { transport.OpenClient(); }
        catch (Exception e) { message = e.Message; Render(); }
    }

    // ---- Sidebar ----

    void Reload()
    {
        var filtered = VpnProfile.Sorted(profiles)
            .Where(p => search.Text.Length == 0 || (p.Name + " " + p.Server).Contains(search.Text, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var p in filtered) list.Items.Add(p);
        list.SelectedItem = filtered.FirstOrDefault(p => p.Id == selectedId);
        list.EndUpdate();
        Render();
    }

    void DrawProfile(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var p = (VpnProfile)list.Items[e.Index];
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Theme.Sidebar)) g.FillRectangle(bg, e.Bounds);
        var r = Rectangle.Inflate(e.Bounds, -LogicalToDeviceUnits(4), -LogicalToDeviceUnits(2));
        if ((e.State & DrawItemState.Selected) != 0)
        {
            using var path = Theme.Rounded(r, LogicalToDeviceUnits(6));
            using var sel = new SolidBrush(Theme.Selection);
            g.FillPath(sel, path);
        }
        int pad = LogicalToDeviceUnits(10), iconW = LogicalToDeviceUnits(22);
        using var iconFont = Theme.Icons(12);
        TextRenderer.DrawText(g, p.Favorite ? Theme.Star : Theme.Network, iconFont,
            new Rectangle(r.X + pad, r.Y, iconW, r.Height), p.Favorite ? Theme.Orange : Theme.Teal,
            TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        int textX = r.X + pad + iconW + LogicalToDeviceUnits(8), dot = LogicalToDeviceUnits(7);
        var textW = r.Right - textX - pad - dot - LogicalToDeviceUnits(6);
        using var nameFont = Theme.Semibold(9.5f);
        using var serverFont = Theme.Ui(8.5f);
        var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, p.Name, nameFont, new Rectangle(textX, r.Y + LogicalToDeviceUnits(7), textW, r.Height / 2), SystemColors.ControlText, flags);
        TextRenderer.DrawText(g, p.Server, serverFont, new Rectangle(textX, r.Y + r.Height / 2, textW, r.Height / 2), Theme.Secondary, flags);
        if (IsConnected(p))
        {
            using var green = new SolidBrush(Theme.Green);
            g.FillEllipse(green, r.Right - pad - dot, r.Y + (r.Height - dot) / 2, dot, dot);
        }
    }

    // ---- Detail pane ----

    void Render()
    {
        add.Enabled = ready && !Busy;
        var key = string.Join("|", Selected, selectedId, state, connector.ActiveProfile, Busy, ready, message, monitoringError, notice,
                              savedPasswords.Contains(selectedId ?? Guid.Empty), detail.ClientSize.Width);
        if (key == renderedKey) return;
        renderedKey = key;
        list.Invalidate();
        var width = detail.ClientSize.Width - detail.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth;

        content.SuspendLayout();
        foreach (Control c in content.Controls.Cast<Control>().ToList()) c.Dispose();
        content.Controls.Clear();
        content.Controls.Add(StatusBar(width));
        if (message is not null) content.Controls.Add(ErrorCard(width, message));
        if (Selected is { } p) foreach (var c in ProfileDetail(p, width)) content.Controls.Add(c);
        else content.Controls.Add(EmptyState(width));
        content.ResumeLayout();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); if (IsHandleCreated) Render(); }

    Control StatusBar(int width)
    {
        var card = new Card { Fill = Theme.StatusBar, Width = width, Height = 52, Margin = new Padding(0, 0, 0, 24), Padding = new Padding(14, 10, 14, 10) };
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Color.Transparent };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var dot = new Dot(LogicalToDeviceUnits(9))
        {
            Fill = monitoringError is not null ? Theme.Orange : state == VpnState.Connected ? Theme.Green : Theme.Gray,
            Margin = new Padding(0, LogicalToDeviceUnits(10), 10, 0),
        };
        var title = monitoringError is not null ? "État VPN indisponible"
            : state == VpnState.Connected ? $"{ActiveProfile?.Name ?? "NetExtender"} · Connecté"
            : "Aucun VPN SonicWall actif";
        var texts = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Color.Transparent, WrapContents = false, Margin = new Padding(0, 5, 0, 0) };
        texts.Controls.Add(Theme.Text(title, Theme.Semibold(9.5f)));
        if (monitoringError is not null) { texts.Controls.Add(Theme.Text(monitoringError, Theme.Ui(8.5f), Theme.Secondary)); card.Height = 64; }
        var actions = new FlowLayoutPanel { AutoSize = true, BackColor = Color.Transparent, WrapContents = false, Margin = Padding.Empty };
        if (Busy)
        {
            actions.Controls.Add(new ProgressBar { Style = ProgressBarStyle.Marquee, Width = 60, Height = 8, Margin = new Padding(0, 13, 10, 0) });
            actions.Controls.Add(Bordered("Afficher NetExtender", (_, _) => OpenNetExtender()));
        }
        if (state == VpnState.Connected || Busy)
            actions.Controls.Add(Bordered(Busy ? "Annuler et déconnecter" : "Déconnecter", (_, _) =>
            {
                if (Busy) operation?.Cancel(); else _ = DisconnectAsync();
            }));
        row.Controls.AddRange([dot, texts, actions]);
        card.Controls.Add(row);
        return card;
    }

    Control ErrorCard(int width, string text)
    {
        var card = new Card { Fill = Theme.ErrorCard, MinimumSize = new Size(width, 0), AutoSize = true, Margin = new Padding(0, 0, 0, 24), Padding = new Padding(16) };
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Color.Transparent, WrapContents = false };
        var head = new FlowLayoutPanel { AutoSize = true, BackColor = Color.Transparent, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
        head.Controls.Add(Theme.Glyph(Theme.Warning, 11, Theme.Orange));
        head.Controls.Add(Theme.Text("Connexion impossible", Theme.Semibold(10)));
        stack.Controls.Add(head);
        stack.Controls.Add(Theme.Text(text, Theme.Ui(9.5f), maxWidth: width - 40));
        var open = Bordered("Afficher NetExtender", (_, _) => OpenNetExtender());
        open.Margin = new Padding(0, 10, 0, 0);
        stack.Controls.Add(open);
        card.Controls.Add(stack);
        return card;
    }

    IEnumerable<Control> ProfileDetail(VpnProfile p, int width)
    {
        var connected = IsConnected(p);

        var header = new TableLayoutPanel { MinimumSize = new Size(width, 0), AutoSize = true, ColumnCount = 2, BackColor = Color.Transparent, Margin = new Padding(0, 0, 0, 22) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var titles = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Color.Transparent, WrapContents = false };
        titles.Controls.Add(Theme.Text(p.Name, Theme.Ui(24, FontStyle.Bold), maxWidth: width - 60));
        titles.Controls.Add(Theme.Text("SonicWall SSL VPN", Theme.Ui(10), Theme.Secondary));
        var edit = new PillButton { Glyph = Theme.Edit, Width = 34, Height = 30, Enabled = !Busy && ready };
        edit.Click += (_, _) => Edit(p);
        tips.SetToolTip(edit, "Modifier le profil");
        header.Controls.Add(titles);
        header.Controls.Add(edit);
        yield return header;

        var info = new Card { MinimumSize = new Size(width, 0), AutoSize = true, Radius = 16, Padding = new Padding(22), Margin = new Padding(0, 0, 0, 22) };
        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, BackColor = Color.Transparent };
        void Row(string label, Control value)
        {
            grid.Controls.Add(Theme.Text(label, Theme.Ui(10), Theme.Secondary).With(l => l.Margin = new Padding(0, 0, 24, 18)));
            value.Margin = new Padding(0, 0, 0, 18);
            grid.Controls.Add(value);
        }
        Row("Serveur", Theme.Text(p.Server, Theme.Ui(10)));
        Row("Identifiant", Theme.Text(p.Username, Theme.Ui(10)));
        Row("Domaine", Theme.Text(p.Domain, Theme.Ui(10)));
        var saved = savedPasswords.Contains(p.Id);
        var pw = new FlowLayoutPanel { AutoSize = true, BackColor = Color.Transparent, WrapContents = false };
        pw.Controls.Add(Theme.Glyph(saved ? Theme.Lock : Theme.Key, 10, saved ? Theme.Teal : Theme.Secondary));
        pw.Controls.Add(Theme.Text(saved ? "Enregistré dans le Gestionnaire d’identifiants" : "À enregistrer",
                                   Theme.Ui(10), saved ? Theme.Teal : Theme.Secondary));
        Row("Mot de passe", pw);
        info.Controls.Add(grid);
        yield return info;

        var connect = new PillButton
        {
            Prominent = true, Width = width, Height = 44, Font = Theme.Semibold(10.5f),
            Glyph = connected ? Theme.Check : Theme.Bolt,
            Text = connected ? "Connecté" : state == VpnState.Connected ? "Basculer vers ce VPN" : "Connecter",
            Enabled = !Busy && ready && !connected && monitoringError is null,
            Margin = new Padding(0, 0, 0, 12),
        };
        connect.Click += (_, _) => _ = ConnectAsync(p);
        tips.SetToolTip(connect, "Ctrl+Entrée");
        yield return connect;

        if (notice is not null) yield return Theme.Text(notice, Theme.Ui(9.5f), Theme.Secondary, width).With(l => l.Margin = new Padding(0, 0, 0, 12));

        var footnote = new FlowLayoutPanel { MinimumSize = new Size(width, 0), AutoSize = true, BackColor = Color.Transparent, WrapContents = false, Margin = new Padding(0, 30, 0, 8) };
        footnote.Controls.Add(Theme.Glyph(Theme.Shield, 10, Theme.Teal));
        footnote.Controls.Add(Theme.Text("Mots de passe conservés dans le Gestionnaire d’identifiants de ce PC. NetExtender assure la connexion ; SonicSwitch te demande les codes MFA si nécessaire.",
                                         Theme.Ui(8.5f), Theme.Secondary, width - 30));
        yield return footnote;

        var links = new TableLayoutPanel { MinimumSize = new Size(width, 0), AutoSize = true, ColumnCount = 2, BackColor = Color.Transparent };
        links.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        links.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var open = new LinkLabel { Text = "Ouvrir NetExtender", AutoSize = true, LinkColor = Theme.Teal, ActiveLinkColor = Theme.TealHover, LinkBehavior = LinkBehavior.HoverUnderline, BackColor = Color.Transparent };
        open.LinkClicked += (_, _) => OpenNetExtender();
        var trash = new Label
        {
            Text = Theme.Trash, Font = Theme.Icons(11), ForeColor = Busy || !ready ? Theme.Gray : Color.Firebrick,
            AutoSize = true, Cursor = Cursors.Hand, BackColor = Color.Transparent,
        };
        trash.Click += (_, _) => { if (!Busy && ready) Delete(p); };
        tips.SetToolTip(trash, "Supprimer de SonicSwitch");
        links.Controls.Add(open);
        links.Controls.Add(trash);
        yield return links;
    }

    Control EmptyState(int width)
    {
        var stack = new TableLayoutPanel { MinimumSize = new Size(width, 0), AutoSize = true, ColumnCount = 1, BackColor = Color.Transparent, Margin = new Padding(0, 120, 0, 0) };
        Control Center(Control c) { c.Anchor = AnchorStyles.None; return c; }
        stack.Controls.Add(Center(Theme.Glyph(Theme.Network, 36, Theme.Teal)));
        stack.Controls.Add(Center(Theme.Text("Choisis ton prochain VPN", Theme.Semibold(16)).With(l => l.Margin = new Padding(0, 12, 0, 6))));
        stack.Controls.Add(Center(Theme.Text("Sélectionne un profil ou ajoute un serveur SonicWall.", Theme.Ui(10), Theme.Secondary)));
        var add = new PillButton { Prominent = true, Text = "Ajouter un VPN", Width = 160, Enabled = ready && !Busy, Margin = new Padding(0, 14, 0, 0) };
        add.Click += (_, _) => Edit(null);
        stack.Controls.Add(Center(add));
        return stack;
    }

    static PillButton Bordered(string text, EventHandler click)
    {
        var b = new PillButton { Text = text, Height = 30, Margin = new Padding(6, 1, 0, 0) };
        b.Width = TextRenderer.MeasureText(text, b.Font).Width + 28;
        b.Click += click;
        return b;
    }

    // ---- Tray menu (same entries as the macOS menu bar) ----

    void BuildTrayMenu()
    {
        var menu = tray.ContextMenuStrip!;
        menu.Items.Clear();
        void Info(string text) => menu.Items.Add(new ToolStripMenuItem(text) { Enabled = false });
        Info(monitoringError is not null ? "État VPN indisponible"
             : state == VpnState.Connected ? $"{ActiveProfile?.Name ?? "NetExtender"} · Connecté" : "VPN déconnecté");
        if (Busy) Info("Opération en cours…");
        if (message is not null) Info("Échec : ouvrir SonicSwitch pour les détails");
        menu.Items.Add(new ToolStripSeparator());
        foreach (var p in VpnProfile.Sorted(profiles))
        {
            var item = new ToolStripMenuItem(p.Name) { Checked = IsConnected(p), Enabled = !Busy && ready };
            item.Click += (_, _) => { ShowWindow(); _ = ConnectAsync(p); };
            menu.Items.Add(item);
        }
        if (Busy || state == VpnState.Connected)
            menu.Items.Add(Busy ? "Annuler et déconnecter" : "Déconnecter", null, (_, _) =>
            {
                if (Busy) operation?.Cancel(); else _ = DisconnectAsync();
            });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Ouvrir SonicSwitch", null, (_, _) => ShowWindow());
        menu.Items.Add("Afficher NetExtender", null, (_, _) => OpenNetExtender());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quitter SonicSwitch", null, (_, _) => { quitting = true; Close(); });
    }

    // ---- State and actions ----

    async Task RefreshAsync()
    {
        if (refreshing || Busy) return;
        refreshing = true;
        try
        {
            state = await transport.StatusAsync(CancellationToken.None);
            monitoringError = state == VpnState.Unknown ? "NetExtender ne renvoie pas d’état reconnu." : null;
        }
        catch (VpnException e) { state = VpnState.Unknown; monitoringError = e.Message; }
        finally { refreshing = false; }
        connector.Observe(state);
        var status = monitoringError is not null ? "État VPN indisponible"
            : state == VpnState.Connected ? $"{ActiveProfile?.Name ?? "NetExtender"} · Connecté" : "VPN déconnecté";
        tray.Text = ("SonicSwitch — " + status)[..Math.Min(63, ("SonicSwitch — " + status).Length)];
        Render();
    }

    async Task ImportAsync(bool showResult)
    {
        if (!ready) return;
        try
        {
            var found = await transport.SavedProfilesAsync(CancellationToken.None);
            var added = found.Where(f => !profiles.Any(p => Same(p, f))).ToList();
            if (added.Count > 0)
            {
                store.Save(profiles.Concat(added));
                profiles.AddRange(added);
                selectedId ??= added[0].Id;
                Reload();
            }
            if (showResult) { notice = added.Count == 0 ? "Aucun nouveau profil NetExtender." : $"{added.Count} profil(s) importé(s). Ajoute leur mot de passe avec le crayon."; Render(); }
        }
        catch (VpnException e) { if (showResult) { message = e.Message; Render(); } }

        static bool Same(VpnProfile a, VpnProfile b) =>
            string.Equals(a.Server, b.Server, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.Username, b.Username, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.Domain, b.Domain, StringComparison.OrdinalIgnoreCase);
    }

    void Edit(VpnProfile? profile)
    {
        if (!ready || Busy) return;
        var existing = profile is not null;
        profile ??= new VpnProfile();
        using var editor = new ProfileEditor(profile, existing, savedPasswords.Contains(profile.Id), Save);
        editor.ShowDialog(this);
    }

    /// <summary>Saves the profile then its secret; restores the file if the secret cannot be written.</summary>
    void Save(VpnProfile profile, string password, bool forget)
    {
        var updated = profiles.Where(p => p.Id != profile.Id).Append(profile).ToList();
        var previous = profiles.ToList();
        store.Save(updated);
        try
        {
            if (forget) vault.Delete(profile.Id);
            else if (password.Length > 0) vault.Save(password, profile.Id);
        }
        catch
        {
            store.Save(previous);
            throw;
        }
        profiles.Clear();
        profiles.AddRange(updated);
        if (vault.Contains(profile.Id)) savedPasswords.Add(profile.Id); else savedPasswords.Remove(profile.Id);
        selectedId = profile.Id;
        Reload();
    }

    void Delete(VpnProfile profile)
    {
        var confirm = new TaskDialogButton("Supprimer le profil et son mot de passe");
        var page = new TaskDialogPage
        {
            Caption = "SonicSwitch", Heading = "Supprimer ce profil de SonicSwitch ?",
            Text = "La configuration dans NetExtender et la connexion actuelle sont conservées.",
            Icon = TaskDialogIcon.Warning, Buttons = { confirm, TaskDialogButton.Cancel },
            DefaultButton = TaskDialogButton.Cancel,
        };
        if (TaskDialog.ShowDialog(this, page) != confirm) return;
        var previous = profiles.ToList();
        try
        {
            store.Save(profiles.Where(p => p.Id != profile.Id));
            try { vault.Delete(profile.Id); }
            catch { store.Save(previous); throw; }
        }
        catch (Exception e) { message = e.Message; Render(); return; }
        profiles.RemoveAll(p => p.Id == profile.Id);
        savedPasswords.Remove(profile.Id);
        selectedId = VpnProfile.Sorted(profiles).FirstOrDefault()?.Id;
        Reload();
    }

    async Task ConnectAsync(VpnProfile profile)
    {
        if (Busy || !ready || IsConnected(profile)) return;
        operation = new CancellationTokenSource();
        message = null;
        selectedId = profile.Id;
        notice = "Lecture du mot de passe…";
        Reload();
        try
        {
            // Read before disconnecting, so a missing secret leaves the current VPN alone.
            var password = vault.Read(profile.Id);
            await connector.ConnectAsync(profile, password,
                prompt => Task.FromResult(Invoke(() => CodePrompt.Ask(Visible ? this : null, profile.Name, prompt))),
                stage => BeginInvoke(() =>
                {
                    notice = stage == ConnectionStage.Disconnecting ? "Déconnexion du VPN précédent…"
                        : $"NetExtender établit le tunnel vers {profile.Name}…";
                    Render();
                }),
                operation.Token);
            notice = $"Connecté à {profile.Name}.";
            tray.ShowBalloonTip(3000, "SonicSwitch", notice, ToolTipIcon.Info);
        }
        catch (OperationCanceledException) { notice = "Tentative annulée. NetExtender a été déconnecté."; }
        catch (VpnException e) { notice = null; message = e.Message; }
        finally { operation.Dispose(); operation = null; }
        await RefreshAsync();
    }

    async Task DisconnectAsync()
    {
        if (Busy) return;
        operation = new CancellationTokenSource();
        message = null;
        notice = "Déconnexion…";
        Render();
        try
        {
            await connector.DisconnectAsync(operation.Token);
            notice = "VPN SonicWall déconnecté.";
        }
        catch (OperationCanceledException) { notice = null; }
        catch (VpnException e) { notice = null; message = e.Message; }
        finally { operation.Dispose(); operation = null; }
        await RefreshAsync();
    }
}

static class ControlExtensions
{
    public static T With<T>(this T control, Action<T> configure) where T : Control { configure(control); return control; }
}
