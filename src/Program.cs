using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace RangeurMusique
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                var nom = new AssemblyName(e.Name).Name + ".dll";
                var res = Assembly.GetExecutingAssembly().GetManifestResourceNames().FirstOrDefault(r => r.EndsWith(nom, StringComparison.OrdinalIgnoreCase));
                if (res == null) return null;
                using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream(res))
                using (var ms = new MemoryStream()) { st.CopyTo(ms); return Assembly.Load(ms.ToArray()); }
            };
            try { Lecteurs.Enregistrer(); } catch { } // TTA, OptimFROG, DFF, Speex, FLAC dans Ogg
            if (args.Length > 0 && args[0] == "--cli") return Cli(args);
            MiseAJour.Nettoyer();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Signaler(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Signaler(e.ExceptionObject as Exception);
            try { Application.Run(new FenetrePrincipale()); }
            catch (Exception e) { Signaler(e); return 1; }
            return 0;
        }

        /// <summary>Toute erreur est affichée et écrite dans %LOCALAPPDATA%\RangeurMusique\erreur.txt (jamais de fermeture silencieuse).</summary>
        static void Signaler(Exception e)
        {
            var txt = DateTime.Now.ToString("s") + "  " + Environment.OSVersion + "  .NET " + Environment.Version + Environment.NewLine + e + Environment.NewLine + Environment.NewLine;
            string fichier = null;
            try
            {
                var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RangeurMusique");
                Directory.CreateDirectory(d);
                fichier = Path.Combine(d, "erreur.txt");
                File.AppendAllText(fichier, txt, Encoding.UTF8);
            }
            catch { }
            try { MessageBox.Show("Erreur inattendue (aucun fichier n'a été touché) :\n\n" + e?.Message + (fichier != null ? "\n\nDétail enregistré dans :\n" + fichier : ""), "Music Sorter", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            catch { }
        }

        // Mode texte pour les tests : --cli analyser|simuler|appliquer <bibliothèque> <rapport>   |   --cli annuler <journal> <rapport>
        static int Cli(string[] a)
        {
            var sortie = a.Length > 3 ? a[3] : null;
            var sb = new StringBuilder();
            var reg = new Reglages();
            if (a.Contains("--renommer")) reg.RenommerFichiers = true;
            { int k = Array.IndexOf(a, "--wav"); if (k > 0 && k + 1 < a.Length) { reg.ReparerWav = true; reg.DossierOriginauxWav = a[k + 1]; } }
            if (a.Contains("--flac")) reg.ConvertirFlac = true;
            { int k = Array.IndexOf(a, "--structure"); if (k > 0 && k + 1 < a.Length) { reg.ReparerStructure = true; reg.DossierOriginauxStructure = a[k + 1]; } }
            { int k = Array.IndexOf(a, "--doublons"); if (k > 0 && k + 1 < a.Length) { reg.Doublons = true; reg.DossierDoublons = a[k + 1]; } }
            { int k = Array.IndexOf(a, "--qualites"); if (k > 0 && k + 1 < a.Length) Doublons.ChargerQualites(a[k + 1]); }
            if (a[1] == "maj")
            {
                // --cli maj <version simulée> <sortie> [<copie du logiciel à remplacer>]
                try
                {
                    var v = MiseAJour.Chercher(new Version(a[2]));
                    sb.AppendLine(v == null ? "A JOUR" : $"NOUVELLE {v.Version} {v.Taille} {v.Sha256}");
                    if (v != null && a.Length > 4) { MiseAJour.Installer(v, a[4], null); sb.AppendLine("INSTALLE"); }
                }
                catch (Exception e) { sb.AppendLine("ERREUR " + e.Message); }
                File.WriteAllText(a[3], sb.ToString(), Encoding.UTF8);
                return 0;
            }
            if (a[1] == "testmb")
            {
                var r = RechercheAlbum.Choisir(File.ReadAllText(a[2]), a[4], RechercheAlbum.TitrePropre(a[5], a[4]));
                File.WriteAllText(a[3], r == null ? "AUCUN" : $"{r.Album}|{r.Annee}|{r.Type}|titre={RechercheAlbum.TitrePropre(a[5], a[4])}");
                return 0;
            }
            if (a[1] == "structure" || a[1] == "flacstruct")
            {
                // --cli structure <dossier> <sortie> [<dossier de réparation>]
                foreach (var f in Directory.GetFiles(a[2], "*", SearchOption.AllDirectories).Where(x => Structure.Gere(Path.GetExtension(x))).OrderBy(x => x, StringComparer.Ordinal))
                {
                    Structure.Diag d;
                    try { d = Structure.Analyser(f); } catch (Exception e) { sb.AppendLine(f + "\tERREUR D'ANALYSE " + e.GetType().Name + ": " + e.Message); continue; }
                    sb.AppendLine(f + "\t" + (d.Problemes.Count == 0 ? "OK" : d.Texte + (d.Reparable ? "" : " — non réparable : " + d.PourquoiNon))
                        + (d.Abimes.Count > 0 ? "\tSON : " + string.Join(" ; ", d.Abimes) : ""));
                    if (d.Reparable && a.Length > 4)
                    {
                        var o = Path.Combine(a[4], Path.GetFileName(f));
                        if (File.Exists(o)) File.Delete(o);
                        try { Structure.Reparer(f, o); sb.AppendLine("  REPARE OK"); }
                        catch (Exception e) { sb.AppendLine("  REPARATION : " + e.Message + (Environment.GetEnvironmentVariable("RANGEUR_PILE") != null ? "\n" + e.StackTrace : "")); }
                    }
                }
                File.WriteAllText(a[3], sb.ToString());
                return 0;
            }
            if (a[1] == "tagtest")
            {
                // copie chaque fichier dans <sortie>, lit les tags, écrit artiste/artiste album/album en MAJUSCULES, relit
                Directory.CreateDirectory(a[4]);
                foreach (var f in Directory.GetFiles(a[2]).OrderBy(x => x, StringComparer.Ordinal))
                {
                    var c = Path.Combine(a[4], Path.GetFileName(f)); File.Copy(f, c, true);
                    string L(string x) { using (var t = TagLib.File.Create(new LectureSeule(x), TagLib.ReadStyle.None)) return $"[{string.Join("/", t.Tag.Performers ?? new string[0])}|{string.Join("/", t.Tag.AlbumArtists ?? new string[0])}|{t.Tag.Album}|{t.Tag.Title}|{t.Tag.Track}] {t.TagTypesOnDisk}"; }
                    try
                    {
                        var avant = L(c);
                        string[] P, AA; string Al;
                        using (var t = TagLib.File.Create(new LectureSeule(c), TagLib.ReadStyle.None)) { P = t.Tag.Performers ?? new string[0]; AA = t.Tag.AlbumArtists ?? new string[0]; Al = t.Tag.Album ?? ""; }
                        var m = new List<(string, string[], string[])>();
                        if (P.Length > 0) m.Add(("ARTISTE", P, P.Select(x => x.ToUpperInvariant()).ToArray()));
                        if (AA.Length > 0) m.Add(("ARTISTE_ALBUM", AA, AA.Select(x => x.ToUpperInvariant()).ToArray()));
                        if (Al.Length > 0) m.Add(("ALBUM", new[] { Al }, new[] { Al.ToUpperInvariant() }));
                        Tags.Ecrire(c, m);
                        sb.AppendLine($"{Path.GetFileName(f)}\tavant {avant}\tapres {L(c)}");
                    }
                    catch (Exception e) { sb.AppendLine($"{Path.GetFileName(f)}\tERREUR {e.GetType().Name}: {e.Message}"); }
                }
                File.WriteAllText(a[3], sb.ToString()); return 0;
            }
            if (a[1] == "qualite")
            {
                foreach (var f in Directory.GetFiles(a[2], "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
                {
                    try
                    {
                        var q = Qualite.Lire(f);
                        string tit = "", art = "", aa = "", alb = "";
                        using (var t = TagLib.File.Create(new LectureSeule(f), TagLib.ReadStyle.None)) { tit = t.Tag.Title; art = string.Join("/", t.Tag.Performers ?? new string[0]); aa = string.Join("/", t.Tag.AlbumArtists ?? new string[0]); alb = t.Tag.Album; }
                        sb.AppendLine($"{f}\t{q}\t{q.Duree:0.000}s\t{q.Frequence}Hz\t{tit}\t{art}\t{aa}\t{alb}");
                    }
                    catch (Exception e) { sb.AppendLine($"{f}\tERREUR {e.GetType().Name}: {e.Message}" + (Environment.GetEnvironmentVariable("RANGEUR_PILE") != null ? "\n" + e.StackTrace : "")); }
                }
                File.WriteAllText(a[3], sb.ToString()); return 0;
            }
            if (a[1] == "wav")
            {
                foreach (var f in Directory.GetFiles(a[2], "*.wav", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
                {
                    var l = Wav.Lire(f);
                    string V(Wav.Valeurs v) => $"[{v.Titre}|{v.Artiste}|{v.ArtisteAlbum}|{v.Album}|{v.Piste}|{v.Annee}|{v.Genre}]";
                    sb.AppendLine($"{f}\n  propre={l.Propre} decale={l.Decale} finIllisible={l.FinIllisible} riffFaux={l.TailleRiffFausse} blocs={string.Join(",", l.Blocs.Select(b => b.Id.Trim()))} pcm={l.Pcm} {l.Canaux}ch {l.Bits}b {l.Frequence}Hz");
                    sb.AppendLine($"  INFO={V(l.Info)}\n  ID3={V(l.Id3v)}\n  JUNK={V(l.Junk)}\n  => {Wav.ARparer(l) ?? "rien"}");
                    if (a.Length > 4)
                    {
                        var rel = f.Substring(a[2].Length).TrimStart('/', '\\');
                        var o2 = Path.Combine(a[4], rel); Directory.CreateDirectory(Path.GetDirectoryName(o2));
                        try { Wav.Reecrire(f, o2); sb.AppendLine("  REECRIT OK"); } catch (Exception e) { sb.AppendLine("  REECRITURE : " + e.Message); }
                        try { Wav.VersFlac(f, Path.ChangeExtension(o2, ".flac")); sb.AppendLine("  FLAC OK"); } catch (Exception e) { sb.AppendLine("  FLAC : " + e.Message); }
                    }
                }
                File.WriteAllText(a[3], sb.ToString()); return 0;
            }
            if (a[1] == "annuler")
            {
                var pa = Execution.SimulerAnnulation(a[2]);
                sb.AppendLine($"A remettre : {pa.ARemettre.Count}, deja remis : {pa.DejaRemis}, problemes : {pa.Problemes.Count}");
                foreach (var x in pa.Problemes) sb.AppendLine("  " + x);
                var b = Execution.Annuler(pa, null, CancellationToken.None);
                sb.AppendLine($"Remis : {b.Deplaces}, erreurs : {b.Erreurs}, anomalies : {b.Manquants}, dossiers supprimes {b.DossiersSupprimes}, recrees {b.DossiersCrees}, tags remis {b.TagsCorriges}, tags non remis {b.TagsNonCorriges}");
                foreach (var x in b.Lignes) sb.AppendLine("  " + x);
            }
            else
            {
                var an = new Analyse(a[2], reg);
                an.Executer(null, CancellationToken.None);
                int id = Array.IndexOf(a, "--dest"); var plan = new Simulation(an, id > 0 ? a[id + 1] : null).Calculer(null, CancellationToken.None);
                sb.Append(Rapport.Texte(an, plan));
                if (a[1] == "appliquer")
                {
                    var b = Execution.Appliquer(plan, true, null, CancellationToken.None);
                    sb.AppendLine($"=== APPLIQUE : deplaces {b.Deplaces}, erreurs {b.Erreurs}, non touches (modifies) {b.IgnoresModifies}, dossiers vides supprimes {b.DossiersSupprimes}, crees {b.DossiersCrees}, tags corriges {b.TagsCorriges}, non corriges {b.TagsNonCorriges}");
                    sb.AppendLine($"Fichiers avant {b.FichiersAvant}, apres {b.FichiersApres}, anomalies {b.Manquants}, wav reecrits {b.WavReecrits}, flac {b.WavFlac}, wav erreurs {b.WavErreurs}, structure reparees {b.StructReparees}, structure erreurs {b.StructErreurs}");
                    sb.AppendLine("Journal : " + b.Journal);
                    foreach (var x in b.Lignes) sb.AppendLine("  " + x);
                }
            }
            if (sortie != null) File.WriteAllText(sortie, sb.ToString(), Encoding.UTF8); else Console.Write(sb);
            return 0;
        }
    }
}
