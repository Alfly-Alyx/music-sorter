using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RangeurMusique
{
    public class FenetrePrincipale : Form
    {
        TextBox txtSource, txtDest;
        CheckBox chkRenommer, chkZeros, chkDisques, chkVides, chkDoublons, chkWav, chkFlac, chkStructure;
        static string DossierOriginauxDefaut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "WAV d'origine");
        static string DossierOriginauxStructureDefaut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Fichiers d'origine");
        static string DossierDoublonsDefaut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Doublons musique");
        Button btnAnalyser, btnChercher, btnSimuler, btnRanger, btnAnnuler, btnRapport, btnStop, btnMaj;
        Label lblEtat; ProgressBar barre;
        TabControl onglets; TabPage tabAlbums, tabSimu;
        ComboBox cmbFiltre; TextBox txtCherche;
        DataGridView grille;
        // détail
        Label lblDetailDossier, lblDetailRemarques;
        FlowLayoutPanel panChoix;
        TextBox txtArtPerso, txtAlbPerso;
        ListView lvPistes;
        // simulation
        Label lblSimu; ComboBox cmbSimuFiltre; ListView lvOps; TreeView arbre;
        List<Operation> opsAffichees = new List<Operation>();

        Analyse analyse; Plan plan; bool simulationAJour;
        CancellationTokenSource cts;
        bool majEnCours;
        readonly string fichierReglages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RangeurMusique", "reglages.txt");

        static readonly Color CouleurRange = Color.FromArgb(226, 244, 226), CouleurDeplacer = Color.FromArgb(222, 235, 252),
            CouleurVerifier = Color.FromArgb(255, 229, 196), CouleurManque = Color.FromArgb(242, 222, 222), CouleurIntact = Color.FromArgb(236, 236, 236);

        public FenetrePrincipale()
        {
            Text = "Music Sorter " + Application.ProductVersion.Split('+')[0] + " — Artiste \\ Album";
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(1400, 860);
            MinimumSize = new Size(1000, 600);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Construire();
            ChargerReglages();
            MajBoutons();
            Shown += (s, e) => ChercherMaj();
            FormClosing += (s, e) =>
            {
                if (cts != null && !cts.IsCancellationRequested && btnStop.Enabled)
                {
                    if (MessageBox.Show(this, "Une opération est en cours. Quitter quand même ?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) { e.Cancel = true; return; }
                    cts.Cancel();
                }
                SauverReglages();
            };
        }

        // =============== Mise à jour du logiciel ===============

        MiseAJour.Nouvelle nouvelle;

        /// <summary>À chaque lancement : regarde sur GitHub si une version plus récente est publiée. Sans Internet : rien ne s'affiche.</summary>
        async void ChercherMaj()
        {
            try { nouvelle = await Task.Run(() => MiseAJour.Chercher(MiseAJour.VersionActuelle)); } catch { return; }
            if (nouvelle == null || IsDisposed) return;
            btnMaj.Text = "Mise à jour " + nouvelle.Version + " disponible"; btnMaj.Visible = true;
            if (!btnStop.Enabled) ProposerMaj(); // pas de question pendant une analyse ou un rangement : le bouton reste là
        }

        async void ProposerMaj()
        {
            var n = nouvelle;
            if (n == null) return;
            if (btnStop.Enabled) { MessageBox.Show(this, "Une opération est en cours : attends qu'elle soit finie pour mettre à jour.", Text); return; }
            // partie française des notes de version, sans la mise en forme de GitHub
            int en = n.Notes.IndexOf("**English**", StringComparison.OrdinalIgnoreCase);
            n.Notes = (en > 0 ? n.Notes.Substring(0, en) : n.Notes).Replace("**", "").Replace("#", "").Replace("`", "").Trim();
            var notes = n.Notes.Length > 900 ? n.Notes.Substring(0, 900) + "…" : n.Notes;
            if (MessageBox.Show(this, $"Music Sorter {n.Version} est disponible (tu as la {MiseAJour.VersionActuelle}).\n\n{notes}\n\nLa télécharger depuis GitHub et l'installer maintenant ? Le logiciel redémarrera.",
                "Mise à jour", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
            var exe = Application.ExecutablePath; string erreur = null;
            btnMaj.Enabled = false;
            await Executer("Téléchargement de la mise à jour…", (p, t) =>
            {
                try { MiseAJour.Installer(n, exe, p); } catch (Exception ex) { erreur = ex.Message; }
            }, true);
            btnStop.Enabled = false; btnMaj.Enabled = true;
            if (erreur != null)
            {
                lblEtat.Text = "Mise à jour non installée.";
                if (MessageBox.Show(this, "La mise à jour n'a pas pu être installée, la version actuelle est gardée :\n" + erreur + "\n\nOuvrir la page de téléchargement ?", "Mise à jour", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    try { Process.Start(MiseAJour.PageVersions); } catch { }
                return;
            }
            try { Process.Start(exe); } catch (Exception ex) { MessageBox.Show(this, "Mise à jour installée. Relance le logiciel toi-même : " + ex.Message, "Mise à jour"); }
            Close();
        }

        // =============== Construction de l'interface ===============

        void Construire()
        {
            var haut = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(8, 8, 8, 0) };
            haut.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            haut.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            haut.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            txtSource = new TextBox { Dock = DockStyle.Fill };
            txtDest = new TextBox { Dock = DockStyle.Fill };
            var b1 = new Button { Text = "Parcourir…", AutoSize = true };
            var b2 = new Button { Text = "Parcourir…", AutoSize = true };
            b1.Click += (s, e) => Choisir(txtSource, "Dossier de ta bibliothèque musicale");
            b2.Click += (s, e) => Choisir(txtDest, "Dossier où ranger (laisser vide = dans la bibliothèque elle-même)");
            txtSource.TextChanged += (s, e) => { analyse = null; plan = null; simulationAJour = false; MajBoutons(); };
            txtDest.TextChanged += (s, e) => { simulationAJour = false; MajBoutons(); };
            haut.Controls.Add(new Label { Text = "Bibliothèque :", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            haut.Controls.Add(txtSource, 1, 0); haut.Controls.Add(b1, 2, 0);
            haut.Controls.Add(new Label { Text = "Ranger dans :", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
            haut.Controls.Add(txtDest, 1, 1); haut.Controls.Add(b2, 2, 1);
            var aide = new Label { Text = "Vide = range à l'intérieur de la bibliothèque elle-même. Dans les tags, artiste et album sont mis en accord avec le rangement ; les noms de fichiers et les titres changent seulement selon les options cochées. Rien n'est supprimé ni écrasé.", AutoSize = true, ForeColor = Color.DimGray };
            haut.Controls.Add(aide, 1, 2);

            var opts = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
            chkDisques = new CheckBox { Text = "Sous-dossiers CD1, CD2… pour les albums en plusieurs disques", AutoSize = true, Checked = true };
            chkRenommer = new CheckBox { Text = "Renommer aussi les fichiers en « 01 - Titre » (d'après les tags)", AutoSize = true };
            chkZeros = new CheckBox { Text = "Enlever « 00 - » devant les noms de fichiers et les titres", AutoSize = true, Checked = true };
            chkVides = new CheckBox { Text = "Supprimer les dossiers devenus vides", AutoSize = true, Checked = true };
            chkDoublons = new CheckBox { Text = "Doublons de moindre qualité → Bureau\\Doublons musique (copie MP3 gardée pour l'autoradio)", AutoSize = true, Checked = true };
            chkWav = new CheckBox { Text = "WAV : réunir les tags des deux zones (INFO et ID3) et les réécrire proprement (WAV d'origine → Bureau\\WAV d'origine)", AutoSize = true, Checked = true };
            chkFlac = new CheckBox { Text = "Convertir les WAV en FLAC (son identique vérifié, tags et pochette repris ; WAV d'origine → Bureau\\WAV d'origine)", AutoSize = true };
            chkStructure = new CheckBox { Text = "Contrôler la structure de tous les fichiers audio et réparer sans toucher au son (originaux → Bureau\\Fichiers d'origine ; analyse plus longue)", AutoSize = true, Checked = true };
            foreach (var c in new[] { chkDisques, chkZeros, chkRenommer, chkVides, chkDoublons, chkWav, chkFlac, chkStructure }) { c.CheckedChanged += (s, e) => { simulationAJour = false; MajBoutons(); }; opts.Controls.Add(c); }
            haut.Controls.Add(opts, 1, 3);

            var boutons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 4) };
            btnAnalyser = Bouton("1. Analyser", (s, e) => Analyser());
            btnChercher = Bouton("Chercher les albums inconnus (Internet)", (s, e) => ChercherAlbums());
            btnSimuler = Bouton("2. Simuler", (s, e) => Simuler());
            btnRanger = Bouton("3. Ranger pour de vrai", (s, e) => Ranger());
            btnRanger.Font = new Font(Font, FontStyle.Bold);
            btnAnnuler = Bouton("Annuler un rangement…", (s, e) => AnnulerRangement());
            btnRapport = Bouton("Exporter le rapport", (s, e) => Exporter());
            btnStop = Bouton("Arrêter", (s, e) => cts?.Cancel());
            btnStop.Enabled = false;
            btnMaj = Bouton("Mise à jour disponible", (s, e) => ProposerMaj());
            btnMaj.Visible = false; btnMaj.BackColor = CouleurVerifier;
            foreach (var b in new[] { btnAnalyser, btnChercher, btnSimuler, btnRanger, btnAnnuler, btnRapport, btnStop, btnMaj }) boutons.Controls.Add(b);
            haut.Controls.Add(boutons, 1, 4);

            var etat = new TableLayoutPanel { Dock = DockStyle.Top, Height = 30, ColumnCount = 2, Padding = new Padding(8, 0, 8, 0) };
            etat.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            etat.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
            lblEtat = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = "Choisis le dossier de ta bibliothèque puis clique sur « 1. Analyser » (lecture seule)." };
            barre = new ProgressBar { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, Visible = false, MarqueeAnimationSpeed = 30 };
            etat.Controls.Add(lblEtat, 0, 0); etat.Controls.Add(barre, 1, 0);

            onglets = new TabControl { Dock = DockStyle.Fill };
            tabAlbums = new TabPage("Albums (analyse et choix)");
            tabSimu = new TabPage("Simulation (ce qui va bouger)");
            onglets.TabPages.Add(tabAlbums); onglets.TabPages.Add(tabSimu);
            ConstruireAlbums(); ConstruireSimu();

            Controls.Add(onglets);
            Controls.Add(etat);
            Controls.Add(haut);
        }

        Button Bouton(string t, EventHandler h) { var b = new Button { Text = t, AutoSize = true, Padding = new Padding(6, 2, 6, 2), Margin = new Padding(0, 0, 8, 0) }; b.Click += h; return b; }

        void ConstruireAlbums()
        {
            var barreF = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            cmbFiltre = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
            cmbFiltre.Items.AddRange(new object[] { "Tout", "À vérifier (désaccords)", "À déplacer", "Déjà rangés", "Infos manquantes", "Laissés en place (ne pas toucher)", "Choix modifiés par moi" });
            cmbFiltre.SelectedIndex = 1;
            cmbFiltre.SelectedIndexChanged += (s, e) => RemplirGrille();
            txtCherche = new TextBox { Width = 220 };
            txtCherche.TextChanged += (s, e) => RemplirGrille();
            barreF.Controls.Add(new Label { Text = "Afficher :", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            barreF.Controls.Add(cmbFiltre);
            barreF.Controls.Add(new Label { Text = "Chercher :", AutoSize = true, Margin = new Padding(12, 6, 4, 0) });
            barreF.Controls.Add(txtCherche);
            barreF.Controls.Add(Bouton("Tout sélectionner", (s, e) => { grille.SelectAll(); grille.Focus(); lblEtat.Text = $"{grille.SelectedRows.Count} albums sélectionnés (ceux affichés par le filtre)."; }));
            barreF.Controls.Add(new Label { Text = "Pour les lignes sélectionnées :", AutoSize = true, Margin = new Padding(12, 6, 4, 0) });
            barreF.Controls.Add(Bouton("Prendre les tags", (s, e) => ChoixEnMasse("Tags")));
            barreF.Controls.Add(Bouton("Prendre le dossier actuel", (s, e) => ChoixEnMasse("Dossier actuel")));
            barreF.Controls.Add(Bouton("Ne pas toucher", (s, e) => ChoixEnMasse(null)));

            grille = new DataGridView
            {
                Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = true, RowHeadersVisible = false,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None, BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.None
            };
            grille.Columns.Add("statut", "État"); grille.Columns["statut"].Width = 110;
            grille.Columns.Add("actuel", "Dossier actuel"); grille.Columns["actuel"].Width = 330;
            grille.Columns.Add("artiste", "→ Artiste"); grille.Columns["artiste"].Width = 190;
            grille.Columns.Add("album", "→ Album"); grille.Columns["album"].Width = 250;
            grille.Columns.Add("origine", "D'après"); grille.Columns["origine"].Width = 110;
            grille.Columns.Add("nb", "Morceaux"); grille.Columns["nb"].Width = 70;
            grille.Columns.Add("rem", "Pourquoi"); grille.Columns["rem"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; grille.Columns["rem"].MinimumWidth = 200;
            grille.SelectionChanged += (s, e) => AfficherDetail();
            grille.CellDoubleClick += (s, e) => { var g = GroupeSel(); if (g != null && analyse != null) OuvrirDossier(Path.Combine(analyse.Racine, g.DossierRel)); };

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, FixedPanel = FixedPanel.Panel2 };
            split.Panel1.Controls.Add(grille);

            var det = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(6) };
            lblDetailDossier = new Label { AutoSize = true, MaximumSize = new Size(440, 0), Font = new Font(Font, FontStyle.Bold) };
            lblDetailRemarques = new Label { AutoSize = true, MaximumSize = new Size(440, 0), ForeColor = Color.SaddleBrown };
            panChoix = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
            var perso = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
            perso.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); perso.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            txtArtPerso = new TextBox { Dock = DockStyle.Fill }; txtAlbPerso = new TextBox { Dock = DockStyle.Fill };
            perso.Controls.Add(new Label { Text = "Artiste :", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0); perso.Controls.Add(txtArtPerso, 1, 0);
            perso.Controls.Add(new Label { Text = "Album :", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1); perso.Controls.Add(txtAlbPerso, 1, 1);
            var bPerso = Bouton("Utiliser ces noms", (s, e) => ChoixPerso());
            perso.Controls.Add(bPerso, 1, 2);
            lvPistes = new ListView { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false };
            lvPistes.Columns.Add("Fichier", 200); lvPistes.Columns.Add("Artiste (tag)", 120); lvPistes.Columns.Add("Artiste album (tag)", 120);
            lvPistes.Columns.Add("Album (tag)", 140); lvPistes.Columns.Add("Disque", 50); lvPistes.Columns.Add("Piste", 45); lvPistes.Columns.Add("Titre", 160);

            det.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            det.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            det.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            det.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            det.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            det.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            det.Controls.Add(lblDetailDossier, 0, 0);
            det.Controls.Add(lblDetailRemarques, 0, 1);
            det.Controls.Add(panChoix, 0, 2);
            det.Controls.Add(new Label { Text = "Ou saisir toi-même :", AutoSize = true, Margin = new Padding(0, 8, 0, 0) }, 0, 3);
            det.Controls.Add(perso, 0, 4);
            det.Controls.Add(lvPistes, 0, 5);
            split.Panel2.Controls.Add(det);
            tabAlbums.Controls.Add(split);
            tabAlbums.Controls.Add(barreF);
            // Panel2MinSize ne peut être fixé qu'une fois le conteneur à sa vraie taille (sinon exception sous Windows)
            Load += (s, e) =>
            {
                try { split.SplitterDistance = Math.Max(300, split.Width - 520); } catch { }
                try { if (split.Width > 700) split.Panel2MinSize = 380; } catch { }
            };
        }

        void ConstruireSimu()
        {
            var barreS = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            lblSimu = new Label { AutoSize = true, MaximumSize = new Size(1300, 0), Text = "Pas encore de simulation. Clique sur « 2. Simuler » : rien n'est touché.", Margin = new Padding(0, 6, 20, 6) };
            cmbSimuFiltre = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
            cmbSimuFiltre.Items.AddRange(new object[] { "Déplacements prévus", "Nom déjà pris à l'arrivée (laissés en place)", "Doublons identiques (laissés en place)", "Laissés en place", "Déjà en place", "Tout", "Tags corrigés (artiste, album, titre)", "WAV réparés / convertis en FLAC", "Structure réparée", "Son abîmé (signalé)" });
            cmbSimuFiltre.SelectedIndex = 0;
            cmbSimuFiltre.SelectedIndexChanged += (s, e) => RemplirOps();
            barreS.Controls.Add(lblSimu);
            barreS.SetFlowBreak(lblSimu, true);
            barreS.Controls.Add(new Label { Text = "Afficher :", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            barreS.Controls.Add(cmbSimuFiltre);

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            arbre = new TreeView { Dock = DockStyle.Fill };
            var gA = new GroupBox { Text = "Bibliothèque après rangement", Dock = DockStyle.Fill }; gA.Controls.Add(arbre);
            split.Panel1.Controls.Add(gA);
            lvOps = new ListView { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, VirtualMode = true };
            lvOps.Columns.Add("Action", 120); lvOps.Columns.Add("Fichier actuel", 420); lvOps.Columns.Add("Va dans", 420); lvOps.Columns.Add("Détail", 400);
            lvOps.RetrieveVirtualItem += (s, e) =>
            {
                var o = opsAffichees[e.ItemIndex];
                var act = o.Doublon ? "Doublon → Bureau" : o.MisDeCote ? "Mettre de côté" : o.Type == TypeOp.Deplacer ? "Déplacer" : o.Type == TypeOp.DejaEnPlace ? "Déjà en place" : o.Type == TypeOp.DoublonIdentique ? "Doublon identique" : "Laissé en place";
                var wv = plan.Wav.FirstOrDefault(x => x.Op == o);
                foreach (var x in plan.Wav.Where(x => x.Op == o)) act += x.Structure ? " + réparation" : x.Flac ? " + FLAC" : " + tags WAV";
                var it = new ListViewItem(act);
                it.SubItems.Add(Rapport.Rel(plan.Racine, o.Source));
                it.SubItems.Add(o.Cible == null || o.Type != TypeOp.Deplacer ? "" : Rapport.Rel(plan.Destination, o.Cible));
                var tags = plan.Tags.Where(t => t.Op == o).Select(t => $"tag {Rapport.NomChamp(t.Champ)} : « {t.AvantTexte} » → « {t.ApresTexte} »").ToList();
                foreach (var x in plan.Wav.Where(x => x.Op == o)) tags.Add((x.Structure ? "structure : " : x.Flac ? "FLAC : " : "WAV : ") + x.Raison);
                if (o.Fichier?.StructAbime != null) tags.Add("SON ABÎMÉ : " + o.Fichier.StructAbime);
                it.SubItems.Add(string.Join(" ; ", new[] { o.Raison }.Concat(tags).Where(x => !string.IsNullOrEmpty(x))));
                e.Item = it;
            };
            var gO = new GroupBox { Text = "Détail fichier par fichier", Dock = DockStyle.Fill }; gO.Controls.Add(lvOps);
            split.Panel2.Controls.Add(gO);
            Load += (s, e) => { try { split.SplitterDistance = 380; } catch { } };
            tabSimu.Controls.Add(split);
            tabSimu.Controls.Add(barreS);
        }

        // =============== Actions ===============

        Reglages LireReglagesUI() => new Reglages { RenommerFichiers = chkRenommer.Checked, RetirerZeros = chkZeros.Checked, SousDossiersDisques = chkDisques.Checked, SupprimerDossiersVides = chkVides.Checked, Doublons = chkDoublons.Checked, DossierDoublons = DossierDoublonsDefaut,
            ReparerWav = chkWav.Checked, ConvertirFlac = chkFlac.Checked, DossierOriginauxWav = DossierOriginauxDefaut,
            ReparerStructure = chkStructure.Checked, DossierOriginauxStructure = DossierOriginauxStructureDefaut };

        async void Analyser()
        {
            var src = txtSource.Text.Trim();
            if (!Directory.Exists(src)) { MessageBox.Show(this, "Ce dossier n'existe pas.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            var an = new Analyse(src, LireReglagesUI());
            var ok = await Executer("Analyse (lecture seule)…", (p, t) => an.Executer(p, t));
            if (!ok) return;
            analyse = an; plan = null; simulationAJour = false; modifies.Clear();
            lblEtat.Text = Rapport.ResumeAnalyse(an);
            cmbFiltre.SelectedIndex = an.Groupes.Any(g => g.Statut == Statut.AVerifier) ? 1 : 0;
            RemplirGrille();
            lblSimu.Text = "Pas encore de simulation. Clique sur « 2. Simuler » : rien n'est touché.";
            opsAffichees.Clear(); lvOps.VirtualListSize = 0; arbre.Nodes.Clear();
            onglets.SelectedTab = tabAlbums;
            MajBoutons();
        }

        async void ChercherAlbums()
        {
            if (analyse == null) return;
            int n = analyse.Groupes.Where(g => g.AlbumInconnu && !g.NePasToucher).Sum(g => g.Pistes.Count);
            if (MessageBox.Show(this, $"{n} morceaux n'ont pas d'album. Le logiciel va chercher leur album d'origine sur MusicBrainz (base musicale libre, Internet), " +
                $"une recherche par seconde : environ {Math.Max(1, n * 12 / 600)} minute(s).\n\nSeul le nom du dossier proposé change : les fichiers et leurs tags ne sont pas modifiés. " +
                "Chaque album trouvé passe en « À vérifier ».\n\nLancer la recherche ?", "Chercher les albums inconnus", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            (int trouves, int cherches, string erreur) res = (0, 0, null);
            var an = analyse;
            var ok = await Executer("Recherche des albums sur MusicBrainz…", (p, t) => { res = an.ChercherAlbumsInconnus(p, t); });
            simulationAJour = false;
            lblEtat.Text = $"Albums trouvés pour {res.trouves} morceaux sur {res.cherches}." + (res.erreur != null ? " " + res.erreur + " : relance la recherche plus tard pour ceux-là." : "") + " Vérifie-les dans « À vérifier », puis simule.";
            cmbFiltre.SelectedIndex = 1;
            RemplirGrille();
            MajBoutons();
        }

        async void Simuler()
        {
            if (analyse == null) return;
            var reg = LireReglagesUI();
            analyse.Reglages.RenommerFichiers = reg.RenommerFichiers;
            analyse.Reglages.RetirerZeros = reg.RetirerZeros;
            analyse.Reglages.SousDossiersDisques = reg.SousDossiersDisques;
            analyse.Reglages.SupprimerDossiersVides = reg.SupprimerDossiersVides;
            analyse.Reglages.Doublons = reg.Doublons;
            analyse.Reglages.DossierDoublons = reg.DossierDoublons;
            analyse.Reglages.ReparerStructure = reg.ReparerStructure && analyse.StructureLue;
            analyse.Reglages.ReparerWav = reg.ReparerWav && analyse.WavLus;
            analyse.Reglages.ConvertirFlac = reg.ConvertirFlac && analyse.WavLus;
            if ((reg.ReparerStructure && !analyse.StructureLue) || ((reg.ReparerWav || reg.ConvertirFlac) && !analyse.WavLus))
                MessageBox.Show(this, "Une case cochée après l'analyse (structure des fichiers ou WAV) ne compte qu'après une nouvelle analyse : relance « 1. Analyser » pour en profiter.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            var dest = txtDest.Text.Trim();
            if (dest.Length > 0 && !Directory.Exists(dest)) { MessageBox.Show(this, "Le dossier de destination n'existe pas.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            Plan p = null;
            var ok = await Executer("Simulation (rien n'est touché)…", (pr, t) => { p = new Simulation(analyse, dest).Calculer(pr, t); });
            if (!ok) return;
            plan = p; simulationAJour = true;
            var resume = Rapport.ResumePlan(p);
            lblSimu.Text = "SIMULATION : " + resume + (p.Avertissements.Count > 0 ? $"\n{p.Avertissements.Distinct().Count()} albums réunis ou avertissements : voir « Exporter le rapport »." : "");
            lblEtat.Text = "Simulation terminée. Vérifie l'onglet Simulation, puis « 3. Ranger pour de vrai » si ça te va.";
            // seulement des tags à corriger : on montre leur liste, pas une liste de déplacements vide
            if (cmbSimuFiltre.SelectedIndex == 0 && !plan.Deplacements.Any() && plan.Tags.Count > 0) cmbSimuFiltre.SelectedIndex = 6;
            RemplirOps(); RemplirArbre(); RemplirGrille();
            onglets.SelectedTab = tabSimu;
            MajBoutons();
        }

        async void Ranger()
        {
            if (plan == null || !simulationAJour) { MessageBox.Show(this, "Relance d'abord la simulation : quelque chose a changé depuis.", Text); return; }
            int n = plan.Deplacements.Count();
            int nt = plan.Tags.Where(t => t.Champ != "TITRE").Select(t => t.Op).Distinct().Count(), nz = plan.Tags.Count(t => t.Champ == "TITRE");
            if (plan.RienAFaire) { MessageBox.Show(this, "Rien à faire.", Text); return; }
            int ns = plan.Wav.Count(w => w.Structure), nw = plan.Wav.Count - ns;
            var msg = $"{n} fichiers vont être déplacés, exactement comme dans la simulation.\n" +
                      (ns > 0 ? $"{ns} fichiers à la structure abîmée seront réécrits au propre, son vérifié identique (originaux dans {plan.DossierOriginauxStructure}).\n" : "") +
                      (nw > 0 ? $"{nw} WAV seront réparés ou convertis en FLAC (originaux dans {plan.DossierOriginauxWav}).\n" : "") +
                      (nt > 0 ? $"{nt} morceaux auront leurs tags artiste / album mis en accord (majuscules, orthographe retenue, album des copains du dossier).\n" : "") +
                      (nz > 0 ? $"{nz} morceaux auront « 00 - » retiré de leur titre (tag).\n" : "") + "\n" +
                      "• Aucun fichier n'est supprimé, aucun n'est écrasé. Aucun autre tag n'est modifié.\n" +
                      "• Chaque déplacement est noté dans un journal avant d'être fait : « Annuler un rangement… » remet tout en place.\n" +
                      "• Un fichier modifié depuis la simulation n'est pas touché.\n\n" +
                      "Ferme JRiver / MediaMonkey s'ils sont ouverts (ils peuvent bloquer des fichiers).\n\nOn y va ?";
            if (MessageBox.Show(this, msg, "Ranger pour de vrai", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Bilan b = null;
            var p = plan; bool vides = chkVides.Checked;
            var ok = await Executer("Rangement en cours…", (pr, t) => { b = Execution.Appliquer(p, vides, pr, t); }, true);
            if (b == null) return;
            simulationAJour = false; plan = null; analyse = null; modifies.Clear();
            RemplirGrille(); opsAffichees.Clear(); lvOps.VirtualListSize = 0; arbre.Nodes.Clear();
            lblSimu.Text = "Rangement fait. Relance « 1. Analyser » pour voir le nouvel état.";
            AfficherBilan("Rangement terminé", b, true);
            MajBoutons();
        }

        async void AnnulerRangement()
        {
            var racine = txtDest.Text.Trim().Length > 0 ? txtDest.Text.Trim() : txtSource.Text.Trim();
            using (var dlg = new OpenFileDialog { Title = "Choisir le journal du rangement à annuler", Filter = "Journaux de rangement (journal-*.tsv)|journal-*.tsv|Tous|*.*" })
            {
                var dj = Execution.DossierJournaux(racine);
                dlg.InitialDirectory = Directory.Exists(dj) ? dj : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RangeurMusique", "journaux");
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                if (Path.GetFileName(dlg.FileName).Contains("_annulation-")) { MessageBox.Show(this, "Ce fichier est le journal d'une annulation, pas d'un rangement.", Text); return; }
                Execution.PlanAnnulation pa = null;
                try { pa = Execution.SimulerAnnulation(dlg.FileName); }
                catch (Exception ex) { MessageBox.Show(this, "Journal illisible : " + ex.Message, Text); return; }
                int nbTags = pa.TagsARemettre.Select(t => t.Chemin).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                var msg = $"SIMULATION DE L'ANNULATION\n\n{pa.ARemettre.Count} fichiers seront remis à leur emplacement d'origine.\n{pa.DejaRemis} sont déjà à leur place d'origine.\n" +
                          (nbTags > 0 ? $"{nbTags} morceaux : tags remis comme avant (sauf s'ils ont changé depuis).\n" : "") +
                          (pa.Problemes.Count > 0 ? $"{pa.Problemes.Count} cas non touchés :\n  " + string.Join("\n  ", pa.Problemes.Take(8)) + (pa.Problemes.Count > 8 ? "\n  …" : "") + "\n" : "") +
                          "\nRien n'est supprimé ni écrasé. On remet en place ?";
                if (pa.ARemettre.Count == 0 && nbTags == 0) { MessageBox.Show(this, msg.Replace("On remet en place ?", "Rien à faire."), Text); return; }
                if (MessageBox.Show(this, msg, "Annuler un rangement", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                Bilan b = null;
                await Executer("Remise en place…", (pr, t) => { b = Execution.Annuler(pa, pr, t); }, true);
                if (b == null) return;
                analyse = null; plan = null; simulationAJour = false; modifies.Clear();
                RemplirGrille(); opsAffichees.Clear(); lvOps.VirtualListSize = 0; arbre.Nodes.Clear();
                AfficherBilan("Annulation terminée", b, false);
                MajBoutons();
            }
        }

        void AfficherBilan(string titre, Bilan b, bool rangement)
        {
            var sb = new StringBuilder();
            sb.AppendLine(rangement ? $"{b.Deplaces} fichiers déplacés." : $"{b.Deplaces} fichiers remis à leur place d'origine.");
            if (b.IgnoresModifies > 0) sb.AppendLine($"{b.IgnoresModifies} non touchés (changés depuis la simulation ou place prise).");
            if (b.Erreurs > 0) sb.AppendLine($"{b.Erreurs} erreurs (ces fichiers sont restés à leur place).");
            if (b.DossiersRenommes > 0) sb.AppendLine(rangement ? $"{b.DossiersRenommes} dossiers renommés (majuscules)." : $"{b.DossiersRenommes} dossiers remis à leur ancienne casse.");
            if (b.TagsCorriges > 0) sb.AppendLine(rangement ? $"{b.TagsCorriges} morceaux : tags corrigés." : $"{b.TagsCorriges} morceaux : tags remis comme avant.");
            if (b.TagsNonCorriges > 0) sb.AppendLine($"{b.TagsNonCorriges} morceaux dont les tags n'ont pas pu être " + (rangement ? "corrigés" : "remis") + " (voir détail).");
            if (rangement && b.DossiersSupprimes > 0) sb.AppendLine($"{b.DossiersSupprimes} dossiers devenus vides supprimés (recréés en cas d'annulation).");
            if (rangement && b.WavReecrits > 0) sb.AppendLine($"{b.WavReecrits} WAV : tags réparés (les originaux sont dans Bureau\\WAV d'origine).");
            if (rangement && b.WavFlac > 0) sb.AppendLine($"{b.WavFlac} WAV convertis en FLAC, son vérifié identique (les WAV d'origine sont dans Bureau\\WAV d'origine).");
            if (rangement && b.WavErreurs > 0) sb.AppendLine($"{b.WavErreurs} WAV non traités, laissés tels quels (voir détail).");
            if (rangement && b.StructReparees > 0) sb.AppendLine($"{b.StructReparees} fichiers à la structure abîmée réécrits au propre, son vérifié identique (les originaux sont dans Bureau\\Fichiers d'origine).");
            if (rangement && b.StructErreurs > 0) sb.AppendLine($"{b.StructErreurs} fichiers à la structure abîmée non réparés, laissés tels quels (voir détail).");
            int crees = b.WavReecrits + b.WavFlac + b.StructReparees;
            if (rangement) sb.AppendLine($"\nVérification : {b.FichiersAvant} fichiers avant, {b.FichiersApres} après" + (crees > 0 ? $" (dont {crees} fichiers réécrits, originaux gardés)" : "") + (b.FichiersAvant + crees == b.FichiersApres ? " : aucun fichier perdu." : " : ÉCART, voir le journal."));
            sb.AppendLine(b.Manquants == 0 ? "Chaque fichier déplacé a été retrouvé à l'arrivée avec la même taille." : $"ANOMALIES : {b.Manquants} (voir détail).");
            sb.AppendLine("\nJournal : " + b.Journal);
            if (b.Lignes.Count > 0) sb.AppendLine("\n" + string.Join("\n", b.Lignes.Take(15)) + (b.Lignes.Count > 15 ? $"\n… ({b.Lignes.Count - 15} autres, voir le journal)" : ""));
            sb.AppendLine("\nRelance « 1. Analyser » pour voir le nouvel état.");
            lblEtat.Text = titre + " : " + sb.ToString().Split('\n')[0];
            MessageBox.Show(this, sb.ToString(), titre, MessageBoxButtons.OK, b.Erreurs + b.Manquants > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        void Exporter()
        {
            if (analyse == null) return;
            using (var dlg = new SaveFileDialog { Filter = "Texte|*.txt", FileName = "rapport-rangement-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".txt" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(dlg.FileName, Rapport.Texte(analyse, simulationAJour ? plan : null), new UTF8Encoding(true));
                try { Process.Start(dlg.FileName); } catch { }
            }
        }

        async Task<bool> Executer(string titre, Action<IProgress<string>, CancellationToken> travail, bool critique = false)
        {
            cts = new CancellationTokenSource();
            var tok = cts.Token;
            var prog = new Progress<string>(s => lblEtat.Text = s);
            lblEtat.Text = titre; barre.Visible = true;
            ActiverTout(false); btnStop.Enabled = true;
            try { await Task.Run(() => travail(prog, tok)); return true; }
            catch (OperationCanceledException) { lblEtat.Text = "Arrêté."; return false; }
            catch (Exception ex) { lblEtat.Text = "Erreur : " + ex.Message; MessageBox.Show(this, ex.ToString(), "Erreur", MessageBoxButtons.OK, MessageBoxIcon.Error); return false; }
            finally { barre.Visible = false; btnStop.Enabled = false; ActiverTout(true); MajBoutons(); }
        }

        void ActiverTout(bool on) { foreach (var b in new Control[] { btnAnalyser, btnChercher, btnSimuler, btnRanger, btnAnnuler, btnRapport, txtSource, txtDest, chkDisques, chkZeros, chkRenommer, chkVides, chkDoublons, chkWav, chkFlac, chkStructure, grille, panChoix }) b.Enabled = on; }

        void MajBoutons()
        {
            if (btnStop.Enabled) return;
            btnSimuler.Enabled = analyse != null;
            btnChercher.Enabled = analyse != null && analyse.Groupes.Any(g => g.AlbumInconnu && !g.NePasToucher);
            btnRanger.Enabled = plan != null && simulationAJour && !plan.RienAFaire;
            btnRapport.Enabled = analyse != null;
            btnRanger.Text = plan != null && !simulationAJour ? "3. Ranger (re-simuler d'abord)" : "3. Ranger pour de vrai";
        }

        // =============== Grille des albums ===============

        IEnumerable<Groupe> GroupesFiltres()
        {
            if (analyse == null) return Enumerable.Empty<Groupe>();
            IEnumerable<Groupe> l = analyse.Groupes;
            switch (cmbFiltre.SelectedIndex)
            {
                case 1: l = l.Where(g => g.Statut == Statut.AVerifier); break;
                case 2: l = l.Where(g => g.Statut == Statut.ADeplacer); break;
                case 3: l = l.Where(g => g.Statut == Statut.Range); break;
                case 4: l = l.Where(g => g.Statut == Statut.InfosManquantes); break;
                case 5: l = l.Where(g => g.NePasToucher); break;
                case 6: l = l.Where(g => modifies.Contains(g)); break;
            }
            var q = txtCherche.Text.Trim();
            if (q.Length > 0)
                l = l.Where(g => g.DossierRel.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || (g.Choix != null && (g.Choix.Artiste.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || g.Choix.Album.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)));
            return l.OrderBy(g => g.DossierRel, StringComparer.OrdinalIgnoreCase);
        }

        readonly HashSet<Groupe> modifies = new HashSet<Groupe>();

        void RemplirGrille()
        {
            majEnCours = true;
            grille.SuspendLayout();
            grille.Rows.Clear();
            var rows = new List<DataGridViewRow>();
            foreach (var g in GroupesFiltres())
            {
                var r = new DataGridViewRow(); r.CreateCells(grille); r.Tag = g;
                RemplirLigne(r, g);
                rows.Add(r);
            }
            grille.Rows.AddRange(rows.ToArray());
            grille.ResumeLayout();
            majEnCours = false;
            AfficherDetail();
        }

        void RemplirLigne(DataGridViewRow r, Groupe g)
        {
            r.Cells[0].Value = Rapport.NomStatut(g.Statut);
            r.Cells[1].Value = g.DossierActuelAffiche;
            r.Cells[2].Value = g.NePasToucher ? "—" : (simulationAJour && g.ArtisteFinal != null ? g.ArtisteFinal : g.Choix.Artiste);
            r.Cells[3].Value = g.NePasToucher ? "(laissé en place)" : (simulationAJour && g.AlbumFinal != null ? g.AlbumFinal : g.Choix.Album);
            r.Cells[4].Value = g.NePasToucher ? "Ne pas toucher" : g.Choix.Origine;
            r.Cells[5].Value = g.Pistes.Count;
            r.Cells[6].Value = g.Description;
            var c = g.NePasToucher ? CouleurIntact : g.Statut == Statut.Range ? CouleurRange : g.Statut == Statut.ADeplacer ? CouleurDeplacer : g.Statut == Statut.AVerifier ? CouleurVerifier : CouleurManque;
            r.DefaultCellStyle.BackColor = c;
            r.DefaultCellStyle.ForeColor = g.NePasToucher ? Color.DimGray : Color.Black;
        }

        Groupe GroupeSel() => grille.CurrentRow?.Tag as Groupe;

        void AfficherDetail()
        {
            if (majEnCours) return;
            var g = GroupeSel();
            panChoix.Controls.Clear(); lvPistes.Items.Clear();
            if (g == null) { lblDetailDossier.Text = analyse == null ? "" : "Sélectionne un album."; lblDetailRemarques.Text = ""; txtArtPerso.Text = txtAlbPerso.Text = ""; return; }
            lblDetailDossier.Text = "Dossier actuel : " + g.DossierActuelAffiche + (g.Dossier.SousFormat != null ? $"   (sous-dossier de format « {g.Dossier.SousFormat} »)" : "");
            lblDetailRemarques.Text = g.Description;
            panChoix.Controls.Add(new Label { Text = "Ranger cet album dans :", AutoSize = true, Margin = new Padding(0, 8, 0, 2) });
            foreach (var c in g.Candidats)
            {
                var rb = new RadioButton { Text = $"{c.Artiste} \\ {c.Album}   ({c.Origine})", AutoSize = true, Checked = g.Choix == c, Tag = c, MaximumSize = new Size(440, 0) };
                rb.CheckedChanged += (s, e) => { if (rb.Checked && g.Choix != rb.Tag) { g.Choix = (Candidat)rb.Tag; Modifie(g); } };
                panChoix.Controls.Add(rb);
            }
            if (g.Choix != null && !g.Candidats.Contains(g.Choix))
                panChoix.Controls.Add(new RadioButton { Text = $"{g.Choix.Artiste} \\ {g.Choix.Album}   ({g.Choix.Origine})", AutoSize = true, Checked = true, Enabled = false });
            var rn = new RadioButton { Text = "Ne pas toucher à cet album (le laisser où il est)", AutoSize = true, Checked = g.NePasToucher };
            rn.CheckedChanged += (s, e) => { if (rn.Checked && !g.NePasToucher) { g.Choix = null; Modifie(g); } };
            panChoix.Controls.Add(rn);
            txtArtPerso.Text = g.Choix?.Artiste ?? g.Candidats.FirstOrDefault()?.Artiste ?? "";
            txtAlbPerso.Text = g.Choix?.Album ?? g.Candidats.FirstOrDefault()?.Album ?? "";
            lvPistes.BeginUpdate();
            foreach (var f in g.Pistes.OrderBy(x => x.Disque).ThenBy(x => x.Piste).ThenBy(x => x.Nom))
            {
                var it = new ListViewItem(f.Nom);
                it.SubItems.Add(f.TagArtiste ?? ""); it.SubItems.Add(f.TagArtisteAlbum ?? ""); it.SubItems.Add(f.TagAlbum ?? "");
                it.SubItems.Add(f.Disque > 0 ? f.Disque.ToString() : ""); it.SubItems.Add(f.Piste > 0 ? f.Piste.ToString() : ""); it.SubItems.Add(f.Titre ?? "");
                if (f.ErreurTag != null) it.ForeColor = Color.Firebrick;
                lvPistes.Items.Add(it);
            }
            lvPistes.EndUpdate();
        }

        void Modifie(Groupe g)
        {
            modifies.Add(g);
            simulationAJour = false;
            foreach (DataGridViewRow r in grille.Rows) if (r.Tag == g) RemplirLigne(r, g);
            MajBoutons();
        }

        void ChoixPerso()
        {
            var g = GroupeSel(); if (g == null) return;
            var a = txtArtPerso.Text.Trim(); var b = txtAlbPerso.Text.Trim();
            if (a.Length == 0 || b.Length == 0) { MessageBox.Show(this, "Il faut un artiste et un album.", Text); return; }
            g.Choix = new Candidat { Origine = "Personnalisé", Artiste = a, Album = b };
            Modifie(g); AfficherDetail();
        }

        void ChoixEnMasse(string origine)
        {
            var sel = grille.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag as Groupe).Where(g => g != null).ToList();
            if (sel.Count == 0) return;
            int faits = 0;
            foreach (var g in sel)
            {
                if (origine == null) { if (!g.NePasToucher) { g.Choix = null; Modifie(g); } faits++; continue; }
                var c = g.Candidats.FirstOrDefault(x => x.Origine == origine) ?? (origine == "Tags" ? g.Candidats.FirstOrDefault(x => x.Origine.StartsWith("Tags")) : null);
                if (c != null) { if (g.Choix != c) { g.Choix = c; Modifie(g); } faits++; }
            }
            lblEtat.Text = $"{faits} albums sur {sel.Count} modifiés" + (faits < sel.Count ? " (les autres n'ont pas ce choix possible)." : ".");
            AfficherDetail();
        }

        // =============== Simulation : affichage ===============

        void RemplirOps()
        {
            opsAffichees.Clear();
            if (plan != null)
            {
                IEnumerable<Operation> l = plan.Ops;
                switch (cmbSimuFiltre.SelectedIndex)
                {
                    case 0: l = l.Where(o => o.Type == TypeOp.Deplacer); break;
                    case 1: l = l.Where(o => o.Type == TypeOp.Ignore && (o.Raison ?? "").StartsWith("Un fichier différent")); break;
                    case 2: l = l.Where(o => o.Type == TypeOp.DoublonIdentique); break;
                    case 3: l = l.Where(o => o.Type == TypeOp.Ignore); break;
                    case 4: l = l.Where(o => o.Type == TypeOp.DejaEnPlace); break;
                    case 6: { var avecTags = new HashSet<Operation>(plan.Tags.Select(t => t.Op)); l = l.Where(avecTags.Contains); break; }
                    case 7: { var w = new HashSet<Operation>(plan.Wav.Where(x => !x.Structure).Select(x => x.Op)); l = l.Where(w.Contains); break; }
                    case 8: { var w = new HashSet<Operation>(plan.Wav.Where(x => x.Structure).Select(x => x.Op)); l = l.Where(w.Contains); break; }
                    case 9: l = l.Where(o => o.Fichier?.StructAbime != null); break;
                }
                opsAffichees = l.ToList();
            }
            lvOps.VirtualListSize = opsAffichees.Count;
            lvOps.Invalidate();
        }

        void RemplirArbre()
        {
            arbre.BeginUpdate(); arbre.Nodes.Clear();
            if (plan != null)
            {
                var finaux = plan.Ops.Where(o => o.Fichier.EstAudio && (o.Type == TypeOp.Deplacer || o.Type == TypeOp.DejaEnPlace))
                    .Select(o => new { o, rel = Rapport.Rel(plan.Destination, o.Cible) })
                    .Select(x => new { x.o, parts = x.rel.Split(Noms.SepC) })
                    .Where(x => x.parts.Length >= 3)
                    .GroupBy(x => x.parts[0], StringComparer.OrdinalIgnoreCase).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase);
                foreach (var art in finaux)
                {
                    var na = new TreeNode($"{art.Key}  ({art.Count()})");
                    foreach (var alb in art.GroupBy(x => x.parts[1], StringComparer.OrdinalIgnoreCase).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        int bouge = alb.Count(x => x.o.Type == TypeOp.Deplacer);
                        var nb = new TreeNode($"{alb.Key}  ({alb.Count()} morceaux{(bouge > 0 ? $", {bouge} arrivent" : "")})");
                        if (bouge > 0) nb.ForeColor = Color.RoyalBlue;
                        foreach (var sd in alb.Where(x => x.parts.Length > 3).GroupBy(x => string.Join(Noms.Sep, x.parts.Skip(2).Take(x.parts.Length - 3))))
                            nb.Nodes.Add($"{sd.Key}  ({sd.Count()})");
                        na.Nodes.Add(nb);
                    }
                    arbre.Nodes.Add(na);
                }
            }
            arbre.EndUpdate();
        }

        // =============== Divers ===============

        void Choisir(TextBox t, string desc)
        {
            using (var d = new FolderBrowserDialog { Description = desc, ShowNewFolderButton = true })
            {
                if (Directory.Exists(t.Text)) d.SelectedPath = t.Text;
                if (d.ShowDialog(this) == DialogResult.OK) t.Text = d.SelectedPath;
            }
        }

        static void OuvrirDossier(string d) { try { if (Directory.Exists(d)) Process.Start("explorer.exe", "\"" + d + "\""); } catch { } }

        void ChargerReglages()
        {
            try
            {
                if (!File.Exists(fichierReglages)) return;
                foreach (var l in File.ReadAllLines(fichierReglages, Encoding.UTF8))
                {
                    int i = l.IndexOf('='); if (i < 0) continue;
                    var k = l.Substring(0, i); var v = l.Substring(i + 1);
                    if (k == "source") txtSource.Text = v;
                    else if (k == "dest") txtDest.Text = v;
                    else if (k == "zeros") chkZeros.Checked = v == "1";
                    else if (k == "renommer") chkRenommer.Checked = v == "1";
                    else if (k == "disques") chkDisques.Checked = v == "1";
                    else if (k == "vides") chkVides.Checked = v == "1";
                    else if (k == "doublons") chkDoublons.Checked = v == "1";
                    else if (k == "wav") chkWav.Checked = v == "1";
                    else if (k == "flac") chkFlac.Checked = v == "1";
                    else if (k == "structure") chkStructure.Checked = v == "1";
                }
            }
            catch { }
        }

        void SauverReglages()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fichierReglages));
                File.WriteAllLines(fichierReglages, new[] { "source=" + txtSource.Text, "dest=" + txtDest.Text, "renommer=" + (chkRenommer.Checked ? "1" : "0"), "zeros=" + (chkZeros.Checked ? "1" : "0"),
                    "disques=" + (chkDisques.Checked ? "1" : "0"), "vides=" + (chkVides.Checked ? "1" : "0"), "doublons=" + (chkDoublons.Checked ? "1" : "0"),
                    "wav=" + (chkWav.Checked ? "1" : "0"), "flac=" + (chkFlac.Checked ? "1" : "0"), "structure=" + (chkStructure.Checked ? "1" : "0") }, Encoding.UTF8);
            }
            catch { }
        }
    }
}
