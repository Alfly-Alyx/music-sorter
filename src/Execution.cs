using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace RangeurMusique
{
    public class Bilan
    {
        public int WavReecrits, WavFlac, WavErreurs, StructReparees, StructErreurs;
        public int Deplaces, Erreurs, IgnoresModifies, DossiersSupprimes, DossiersCrees, DossiersRenommes, TagsCorriges, TagsNonCorriges;
        public int FichiersAvant, FichiersApres, Manquants;
        public string Journal;
        public List<string> Lignes = new List<string>();
    }

    /// <summary>Déplacement réel, journalisé ligne par ligne AVANT chaque action, et annulation.</summary>
    public static class Execution
    {
        public static string DossierJournaux(string destination) => Path.Combine(destination, Analyse.DossierInterne);

        public static Bilan Appliquer(Plan plan, bool supprimerVides, IProgress<string> progres, CancellationToken stop)
        {
            var b = new Bilan();
            // ce qui sort (mis de côté, doublons) part d'abord, pour libérer les noms
            var ops = plan.Deplacements.OrderBy(o => o.MisDeCote ? 0 : 1).ToList();
            // numéros = ordre réel des déplacements : l'annulation les reprend exactement à l'envers
            { int n0 = 0; foreach (var o in ops) o.Id = ++n0; }
            Directory.CreateDirectory(DossierJournaux(plan.Destination));
            b.Journal = Path.Combine(DossierJournaux(plan.Destination), "journal-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".tsv");
            var racines = new[] { plan.Racine, plan.Destination }.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (plan.DossierDoublons != null && ops.Any(o => o.Doublon)) racines.Add(plan.DossierDoublons);
            if (plan.DossierOriginauxWav != null && plan.Wav.Any(w => !w.Structure) && !racines.Contains(plan.DossierOriginauxWav, StringComparer.OrdinalIgnoreCase)) racines.Add(plan.DossierOriginauxWav);
            if (plan.DossierOriginauxStructure != null && plan.Wav.Any(w => w.Structure) && !racines.Contains(plan.DossierOriginauxStructure, StringComparer.OrdinalIgnoreCase)) racines.Add(plan.DossierOriginauxStructure);
            b.FichiersAvant = Compter(racines);

            using (var j = new Journal(b.Journal))
            {
                j.Ecrire("#RangeurMusique", "journal v1");
                j.Ecrire("#Bibliotheque", plan.Racine);
                j.Ecrire("#Destination", plan.Destination);
                j.Ecrire("#Date", DateTime.Now.ToString("s"));
                if (plan.DossierDoublons != null) j.Ecrire("#Doublons", plan.DossierDoublons);
                var dossiersSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // 1. Majuscules : renommage des dossiers existants dont seule la casse change (via un nom temporaire)
                foreach (var (ancien, nouveau) in plan.DossiersRenommes)
                {
                    try
                    {
                        if (!Directory.Exists(ancien)) continue;
                        var tmp = ancien + ".rangeur-casse";
                        if (Directory.Exists(tmp) || File.Exists(tmp)) continue;
                        j.Ecrire("DOSSIER_RENOMME", ancien, nouveau);
                        Directory.Move(ancien, tmp);
                        Directory.Move(tmp, nouveau);
                        j.Ecrire("OK_DOSSIER", nouveau);
                        b.DossiersRenommes++;
                        // les fichiers prévus dans ce dossier ont maintenant leur chemin avec la nouvelle casse
                        foreach (var op in plan.Ops)
                        {
                            if (op.Source.StartsWith(ancien + Noms.Sep, StringComparison.Ordinal)) op.Source = nouveau + op.Source.Substring(ancien.Length);
                            if (op.Cible != null && op.Cible.StartsWith(ancien + Noms.Sep, StringComparison.Ordinal)) op.Cible = nouveau + op.Cible.Substring(ancien.Length);
                        }
                    }
                    catch (Exception ex) { b.Lignes.Add($"Dossier non renommé (laissé tel quel) : {ancien} — {ex.Message}"); }
                }
                int i = 0;
                var faits = new List<Operation>();
                foreach (var op in ops)
                {
                    if (stop.IsCancellationRequested) { b.Lignes.Add("Arrêt demandé : le reste n'a pas été déplacé."); break; }
                    if (++i % 20 == 0) progres?.Report($"Déplacement {i} / {ops.Count}");
                    try
                    {
                        var fi = new FileInfo(op.Source);
                        if (!fi.Exists || fi.Length != op.Taille || fi.LastWriteTimeUtc != op.Modif)
                        { b.IgnoresModifies++; b.Lignes.Add("Modifié ou disparu depuis la simulation, non touché : " + op.Source); continue; }
                        if (File.Exists(op.Cible) || Directory.Exists(op.Cible))
                        { b.IgnoresModifies++; b.Lignes.Add("La cible existe déjà, non touché : " + op.Cible); continue; }
                        var dc = Path.GetDirectoryName(op.Cible);
                        foreach (var d in DossiersACreer(dc)) { Directory.CreateDirectory(d); j.Ecrire("DOSSIER_CREE", d); b.DossiersCrees++; }
                        j.Ecrire("DEBUT", op.Id.ToString(), op.Source, op.Cible, op.Taille.ToString());
                        Deplacer(op.Source, op.Cible, op.Taille);
                        j.Ecrire("OK", op.Id.ToString());
                        b.Deplaces++;
                        faits.Add(op);
                        dossiersSources.Add(Path.GetDirectoryName(op.Source));
                    }
                    catch (Exception e)
                    {
                        b.Erreurs++;
                        j.Ecrire("ERREUR", op.Id.ToString(), e.Message);
                        b.Lignes.Add($"Erreur (fichier laissé à sa place) : {op.Source} — {e.Message}");
                    }
                }
                if (supprimerVides)
                {
                    dossiersSources.UnionWith(plan.DossiersVidesExistants);
                    foreach (var d in dossiersSources.OrderByDescending(x => x.Length))
                    {
                        var cur = d;
                        while (cur != null && cur.Length > plan.Racine.Length && cur.StartsWith(plan.Racine, StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                if (!Directory.Exists(cur) || Directory.EnumerateFileSystemEntries(cur).Any()) break;
                                j.Ecrire("DOSSIER_SUPPR", cur);
                                Directory.Delete(cur, false); // non récursif : ne supprime qu'un dossier vide
                                b.DossiersSupprimes++;
                            }
                            catch { break; }
                            cur = Path.GetDirectoryName(cur);
                        }
                    }
                }

                // Vérification : chaque fichier déplacé est bien à l'arrivée, avec la même taille (avant toute écriture de tag)
                progres?.Report("Vérification…");
                foreach (var op in faits)
                {
                    var fi = new FileInfo(op.Cible);
                    if (!fi.Exists || fi.Length != op.Taille) { b.Manquants++; b.Lignes.Add("ANOMALIE : introuvable ou taille différente à l'arrivée : " + op.Cible); }
                }

                // Fichiers à la structure abîmée : réécrits au propre AVANT les tags (TagLib écrit ensuite dans un fichier sain)
                int seqR = ops.Count == 0 ? 0 : ops.Max(o => o.Id);
                var deplacesW = new HashSet<Operation>(faits);
                void Remplacer(List<OpWav> liste)
                {
                    int k = 0;
                    foreach (var w in liste)
                    {
                        string quoi = w.Structure ? "Fichier" : "WAV";
                        if (stop.IsCancellationRequested) { b.Lignes.Add($"Arrêt demandé : le reste des {quoi} n'a pas été traité."); break; }
                        progres?.Report((w.Structure ? "Réparation de la structure des fichiers " : w.Flac ? "Conversion en FLAC " : "Réparation des tags WAV ") + $"{++k} / {liste.Count}");
                        var op = w.Op;
                        if (op.Type == TypeOp.Deplacer && !deplacesW.Contains(op)) continue;
                        var place = op.Type == TypeOp.Deplacer ? op.Cible : op.Source;
                        // chemin actuel (un dossier a pu changer de casse depuis la simulation)
                        w.Final = w.Flac ? Path.ChangeExtension(place, ".flac") : place;
                        try
                        {
                            var fi = new FileInfo(place);
                            if (!fi.Exists || fi.Length != op.Taille || fi.LastWriteTimeUtc != op.Modif)
                            { Erreur(w); b.Lignes.Add($"{quoi} non traité (changé depuis la simulation) : " + place); continue; }
                            if (File.Exists(w.Original) || (w.Final != place && File.Exists(w.Final)))
                            { Erreur(w); b.Lignes.Add($"{quoi} non traité (un fichier porte déjà le nom prévu) : " + place); continue; }
                            var temp = w.Temp;
                            for (int n = 2; File.Exists(temp); n++) temp = Path.Combine(Path.GetDirectoryName(w.Temp), Path.GetFileNameWithoutExtension(w.Temp) + " (" + n + ")" + Path.GetExtension(w.Temp));
                            Directory.CreateDirectory(Path.GetDirectoryName(temp));
                            j.Ecrire(w.Structure ? "STRUCTURE_REPAREE" : w.Flac ? "FLAC_ECRIT" : "WAV_ECRIT", place, temp);
                            try
                            {
                                if (w.Structure) Structure.Reparer(place, temp);
                                else if (w.Flac) Wav.VersFlac(place, temp, w.Imposees, w.Repli);
                                else Wav.Reecrire(place, temp, w.Imposees, w.Repli);
                            }
                            catch { try { if (File.Exists(temp)) File.Delete(temp); } catch { } throw; }
                            var tailleNouveau = new FileInfo(temp).Length;
                            // 1. l'original part (copie vérifiée si autre disque)
                            foreach (var d in DossiersACreer(Path.GetDirectoryName(w.Original))) { Directory.CreateDirectory(d); j.Ecrire("DOSSIER_CREE", d); b.DossiersCrees++; }
                            w.IdSortie = ++seqR;
                            j.Ecrire("DEBUT", w.IdSortie.ToString(), place, w.Original, op.Taille.ToString());
                            Deplacer(place, w.Original, op.Taille);
                            j.Ecrire("OK", w.IdSortie.ToString());
                            // 2. le nouveau fichier prend la place
                            w.IdEntree = ++seqR;
                            try
                            {
                                j.Ecrire("DEBUT", w.IdEntree.ToString(), temp, w.Final, tailleNouveau.ToString());
                                Deplacer(temp, w.Final, tailleNouveau);
                                j.Ecrire("OK", w.IdEntree.ToString());
                            }
                            catch (Exception e2)
                            {
                                j.Ecrire("ERREUR", w.IdEntree.ToString(), e2.Message);
                                // l'original revient à sa place
                                j.Ecrire("DEBUT", (++seqR).ToString(), w.Original, place, op.Taille.ToString());
                                Deplacer(w.Original, place, op.Taille);
                                j.Ecrire("OK", seqR.ToString());
                                throw;
                            }
                            w.Fait = true;
                            if (w.Structure)
                            {
                                b.StructReparees++;
                                // les corrections de tags prévues s'appliquent au fichier réparé
                                var nf = new FileInfo(w.Final); op.Taille = nf.Length; op.Modif = nf.LastWriteTimeUtc;
                            }
                            else if (w.Flac) b.WavFlac++; else b.WavReecrits++;
                        }
                        catch (Exception e)
                        {
                            w.Erreur = e.Message; Erreur(w);
                            j.Ecrire(w.Structure ? "ERREUR_STRUCTURE" : "ERREUR_WAV", place, e.Message);
                            b.Lignes.Add($"{quoi} non traité (original laissé à sa place) : {place} — {e.Message}");
                        }
                    }
                }
                void Erreur(OpWav w) { if (w.Structure) b.StructErreurs++; else b.WavErreurs++; }
                if (!stop.IsCancellationRequested && plan.Wav.Any(w => w.Structure))
                {
                    if (plan.DossierOriginauxStructure != null) j.Ecrire("#OriginauxStructure", plan.DossierOriginauxStructure);
                    Remplacer(plan.Wav.Where(w => w.Structure).ToList());
                }

                // Majuscules dans les tags : seulement la casse, seulement si le fichier n'a pas changé depuis la simulation
                if (!stop.IsCancellationRequested)
                {
                    var deplaces = new HashSet<Operation>(faits);
                    int k = 0;
                    var parFichier = plan.Tags.GroupBy(t => t.Op).ToList();
                    foreach (var grp in parFichier)
                    {
                        if (stop.IsCancellationRequested) { b.Lignes.Add("Arrêt demandé : le reste des tags n'a pas été corrigé."); break; }
                        if (++k % 20 == 0) progres?.Report($"Majuscules dans les tags {k} / {parFichier.Count}");
                        var op = grp.Key;
                        if (op.Type == TypeOp.Deplacer && !deplaces.Contains(op)) continue; // resté à sa place suite à un souci : on n'y touche pas
                        var chemin = deplaces.Contains(op) ? op.Cible : op.Source;
                        try
                        {
                            var fi = new FileInfo(chemin);
                            if (!fi.Exists || fi.Length != op.Taille || fi.LastWriteTimeUtc != op.Modif)
                            { b.TagsNonCorriges++; b.Lignes.Add("Tags non corrigés (fichier changé depuis la simulation) : " + chemin); continue; }
                            foreach (var m in grp) j.Ecrire("TAG", chemin, m.Champ, string.Join(ModifTag.SepValeurs.ToString(), m.Avant), string.Join(ModifTag.SepValeurs.ToString(), m.Apres));
                            Tags.Ecrire(chemin, grp.Select(m => (m.Champ, m.Avant, m.Apres)).ToList());
                            j.Ecrire("OK_TAG", chemin);
                            b.TagsCorriges++;
                        }
                        catch (Exception e)
                        {
                            b.TagsNonCorriges++;
                            j.Ecrire("ERREUR_TAG", chemin, e.Message);
                            b.Lignes.Add($"Tags non corrigés : {chemin} — {e.Message}");
                        }
                    }
                }
                // WAV (tags réparés / FLAC) et FLAC réparés : nouveau fichier écrit et vérifié dans _RangeurMusique,
                // l'original part dans le dossier des originaux, le nouveau prend la place
                if (!stop.IsCancellationRequested && plan.Wav.Any(w => !w.Structure))
                {
                    if (plan.DossierOriginauxWav != null) j.Ecrire("#OriginauxWav", plan.DossierOriginauxWav);
                    Remplacer(plan.Wav.Where(w => !w.Structure).ToList());
                }
                j.Ecrire("FIN", DateTime.Now.ToString("s"));
            }
            b.FichiersApres = Compter(racines);
            CopierJournal(b.Journal);
            return b;
        }

        static IEnumerable<string> DossiersACreer(string dossier)
        {
            var l = new List<string>();
            var cur = dossier;
            while (!string.IsNullOrEmpty(cur) && !Directory.Exists(cur)) { l.Add(cur); cur = Path.GetDirectoryName(cur); }
            l.Reverse();
            return l;
        }

        /// <summary>Même disque : renommage (aucune copie). Autre disque : copie, contrôle SHA-256, puis seulement suppression de l'original.</summary>
        static void Deplacer(string source, string cible, long taille)
        {
            if (string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(cible), StringComparison.OrdinalIgnoreCase))
            {
                File.Move(source, cible);
                return;
            }
            var tmp = cible + ".rangeur-tmp";
            File.Copy(source, tmp, false);
            var fs = new FileInfo(source);
            File.SetLastWriteTimeUtc(tmp, fs.LastWriteTimeUtc);
            File.SetCreationTimeUtc(tmp, fs.CreationTimeUtc);
            if (new FileInfo(tmp).Length != taille || Hachage.Sha256(tmp) != Hachage.Sha256(source))
            {
                File.Delete(tmp);
                throw new IOException("Copie différente de l'original : abandon, original conservé");
            }
            File.Move(tmp, cible);
            File.Delete(source);
        }

        static int Compter(IEnumerable<string> racines)
        {
            var vus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in racines)
                try { foreach (var f in Directory.EnumerateFiles(r, "*", SearchOption.AllDirectories)) if (f.IndexOf(Noms.Sep + Analyse.DossierInterne + Noms.Sep, StringComparison.OrdinalIgnoreCase) < 0
                    || f.IndexOf(Noms.Sep + Analyse.DossierInterne + Noms.Sep + "Mis de côté" + Noms.Sep, StringComparison.OrdinalIgnoreCase) >= 0) vus.Add(f); }
                catch { }
            return vus.Count;
        }

        static void CopierJournal(string journal)
        {
            try
            {
                var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RangeurMusique", "journaux");
                Directory.CreateDirectory(d);
                File.Copy(journal, Path.Combine(d, Path.GetFileName(journal)), true);
            }
            catch { }
        }

        // ---------------- Journal ----------------

        public class LigneJ { public int Id; public string Source, Cible; public long Taille; public bool Ok; }

        public static List<LigneJ> LireJournal(string chemin)
        {
            var l = new Dictionary<int, LigneJ>();
            foreach (var ligne in File.ReadAllLines(chemin, Encoding.UTF8))
            {
                var c = ligne.Split('\t');
                if (c[0] == "DEBUT" && c.Length >= 5) l[int.Parse(c[1])] = new LigneJ { Id = int.Parse(c[1]), Source = c[2], Cible = c[3], Taille = long.Parse(c[4]) };
                else if (c[0] == "OK" && l.TryGetValue(int.Parse(c[1]), out var x)) x.Ok = true;
            }
            return l.Values.ToList();
        }

        public class LigneTag { public string Chemin, Champ; public string[] Avant, Apres; }

        /// <summary>Corrections de tags réellement faites (suivies d'un OK_TAG).</summary>
        public static List<LigneTag> LireTags(string chemin)
        {
            var enCours = new List<LigneTag>();
            var faits = new List<LigneTag>();
            var sep = new[] { ModifTag.SepValeurs };
            foreach (var ligne in File.ReadAllLines(chemin, Encoding.UTF8))
            {
                var c = ligne.Split('\t');
                if (c[0] == "TAG" && c.Length >= 5) enCours.Add(new LigneTag { Chemin = c[1], Champ = c[2], Avant = c[3].Split(sep), Apres = c[4].Split(sep) });
                else if (c[0] == "OK_TAG" && c.Length >= 2) { faits.AddRange(enCours.Where(t => t.Chemin == c[1])); enCours.RemoveAll(t => t.Chemin == c[1]); }
                else if (c[0] == "ERREUR_TAG" && c.Length >= 2) enCours.RemoveAll(t => t.Chemin == c[1]);
            }
            return faits;
        }

        public static List<string> DossiersDuJournal(string chemin, string type) =>
            File.ReadAllLines(chemin, Encoding.UTF8).Select(x => x.Split('\t')).Where(c => c[0] == type && c.Length >= 2).Select(c => c[1]).ToList();

        // ---------------- Annulation ----------------

        public class PlanAnnulation
        {
            public string Journal;
            public List<LigneJ> ARemettre = new List<LigneJ>();
            public List<string> Problemes = new List<string>();
            public int DejaRemis;
            public List<LigneTag> TagsARemettre = new List<LigneTag>();
        }

        /// <summary>Simulation de l'annulation : ne touche à rien.</summary>
        public static PlanAnnulation SimulerAnnulation(string journal)
        {
            var p = new PlanAnnulation { Journal = journal };
            // on rejoue l'annulation dans l'ordre où elle sera faite (du dernier déplacement au premier) :
            // un fichier remis en place libère sa place d'arrivée pour le suivant (Windows ignore la casse)
            var liberes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool Existe(string x) => pris.Contains(x) || (!liberes.Contains(x) && File.Exists(x));
            p.TagsARemettre = LireTags(journal);
            foreach (var l in LireJournal(journal).OrderByDescending(x => x.Id))
            {
                bool cible = Existe(l.Cible), source = Existe(l.Source);
                if (cible && !source)
                {
                    p.ARemettre.Add(l);
                    pris.Remove(l.Cible); liberes.Add(l.Cible);
                    liberes.Remove(l.Source); pris.Add(l.Source);
                }
                else if (!cible && source) p.DejaRemis++;
                else if (cible && source) p.Problemes.Add("Les deux existent (non touché) : " + l.Source);
                else p.Problemes.Add("Introuvable aux deux endroits : " + l.Cible);
            }
            return p;
        }

        public static Bilan Annuler(PlanAnnulation p, IProgress<string> progres, CancellationToken stop)
        {
            var b = new Bilan();
            b.Journal = Path.Combine(Path.GetDirectoryName(p.Journal), Path.GetFileNameWithoutExtension(p.Journal) + "_annulation-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".tsv");
            using (var j = new Journal(b.Journal))
            {
                j.Ecrire("#RangeurMusique", "annulation de " + p.Journal);
                // 1. tags remis comme avant (seulement si personne ne les a changés depuis)
                var tagues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var grp in p.TagsARemettre.GroupBy(t => t.Chemin, StringComparer.OrdinalIgnoreCase))
                {
                    if (stop.IsCancellationRequested) break;
                    tagues.Add(grp.Key);
                    try
                    {
                        if (!File.Exists(grp.Key)) { b.Lignes.Add("Tags non remis (fichier introuvable) : " + grp.Key); continue; }
                        Tags.Ecrire(grp.Key, grp.Select(t => (t.Champ, t.Apres, t.Avant)).ToList());
                        j.Ecrire("TAG_REMIS", grp.Key);
                        b.TagsCorriges++;
                    }
                    catch (Exception e) { b.TagsNonCorriges++; b.Lignes.Add($"Tags non remis : {grp.Key} — {e.Message}"); }
                }
                int i = 0;
                foreach (var l in p.ARemettre.OrderByDescending(x => x.Id))
                {
                    if (stop.IsCancellationRequested) break;
                    if (++i % 20 == 0) progres?.Report($"Remise en place {i} / {p.ARemettre.Count}");
                    try
                    {
                        if (File.Exists(l.Source)) { b.IgnoresModifies++; b.Lignes.Add("Déjà un fichier à l'emplacement d'origine, non touché : " + l.Source); continue; }
                        foreach (var d in DossiersACreer(Path.GetDirectoryName(l.Source))) { Directory.CreateDirectory(d); b.DossiersCrees++; }
                        var taille = new FileInfo(l.Cible).Length; // peut différer de l'origine si les tags ont été modifiés
                        j.Ecrire("DEBUT", l.Id.ToString(), l.Cible, l.Source, taille.ToString());
                        Deplacer(l.Cible, l.Source, taille);
                        j.Ecrire("OK", l.Id.ToString());
                        b.Deplaces++;
                    }
                    catch (Exception e) { b.Erreurs++; j.Ecrire("ERREUR", l.Id.ToString(), e.Message); b.Lignes.Add($"Erreur : {l.Cible} — {e.Message}"); }
                }
                // un fichier déplacé deux fois (WAV rangé puis remplacé) repart plus loin : son étape intermédiaire n'a pas à exister
                var suite = new Dictionary<string, LigneJ>(StringComparer.OrdinalIgnoreCase);
                foreach (var x in p.ARemettre) suite[x.Cible] = x;
                foreach (var l in p.ARemettre)
                {
                    var fi = new FileInfo(l.Source);
                    if (!fi.Exists)
                    {
                        // on suit le fichier jusqu'au bout de la chaîne (déplacements remis ensuite, numéros plus petits)
                        var cur = l; int garde = 0;
                        while (!File.Exists(cur.Source) && suite.TryGetValue(cur.Source, out var nx) && nx.Id < cur.Id && garde++ < 10) cur = nx;
                        if (cur != l && File.Exists(cur.Source)) continue;
                    }
                    if (!fi.Exists || (fi.Length != l.Taille && !tagues.Contains(l.Cible))) { b.Manquants++; b.Lignes.Add("ANOMALIE : non revenu : " + l.Source); }
                }
                // dossiers créés par le rangement et redevenus vides
                foreach (var d in DossiersDuJournal(p.Journal, "DOSSIER_CREE").OrderByDescending(x => x.Length))
                    try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) { Directory.Delete(d, false); b.DossiersSupprimes++; } } catch { }
                // dossiers vides supprimés par le rangement : recréés
                foreach (var d in DossiersDuJournal(p.Journal, "DOSSIER_SUPPR"))
                    try { if (!Directory.Exists(d)) { Directory.CreateDirectory(d); b.DossiersCrees++; } } catch { }
                // majuscules : on remet l'ancienne casse des dossiers renommés (ordre inverse)
                var ren = File.ReadAllLines(p.Journal, Encoding.UTF8).Select(x => x.Split('\t')).Where(c => c[0] == "DOSSIER_RENOMME" && c.Length >= 3).Reverse().ToList();
                foreach (var c in ren)
                {
                    try
                    {
                        var ancien = c[1]; var nouveau = c[2];
                        var parent = Path.GetDirectoryName(nouveau);
                        if (!Directory.Exists(parent)) continue;
                        var reel = Directory.GetDirectories(parent).FirstOrDefault(d => string.Equals(Path.GetFileName(d), Path.GetFileName(nouveau), StringComparison.OrdinalIgnoreCase));
                        if (reel == null || Path.GetFileName(reel) == Path.GetFileName(ancien)) continue;
                        var tmp = reel + ".rangeur-casse";
                        if (Directory.Exists(tmp)) continue;
                        Directory.Move(reel, tmp);
                        Directory.Move(tmp, Path.Combine(parent, Path.GetFileName(ancien)));
                        b.DossiersRenommes++;
                    }
                    catch (Exception ex) { b.Lignes.Add($"Casse du dossier non remise : {c[2]} — {ex.Message}"); }
                }
                j.Ecrire("FIN", DateTime.Now.ToString("s"));
            }
            CopierJournal(b.Journal);
            return b;
        }
    }

    /// <summary>Écriture des tags artiste / artiste de l'album / album / titre. Vérifie d'abord que la valeur actuelle est bien celle attendue.</summary>
    static class Tags
    {
        public static void Ecrire(string chemin, List<(string Champ, string[] Attendu, string[] Nouveau)> modifs)
        {
            using (var t = TagLib.File.Create(chemin))
            {
                t.RemoveTags(t.TagTypes & ~t.TagTypesOnDisk); // n'ajoute aucun type de tag qui n'existait pas dans le fichier
                var tag = t.Tag;
                foreach (var m in modifs)
                {
                    var actuel = Lire(tag, m.Champ);
                    if (!actuel.SequenceEqual(m.Attendu, StringComparer.Ordinal))
                        throw new IOException($"tag {m.Champ} changé entre-temps (« {string.Join(" / ", actuel)} ») : non modifié");
                }
                foreach (var m in modifs)
                {
                    if (m.Champ == "ARTISTE") tag.Performers = m.Nouveau;
                    else if (m.Champ == "ARTISTE_ALBUM") tag.AlbumArtists = m.Nouveau;
                    else if (m.Champ == "TITRE") tag.Title = string.IsNullOrEmpty(m.Nouveau[0]) ? null : m.Nouveau[0];
                    else if (m.Champ == "ALBUM") tag.Album = string.IsNullOrEmpty(m.Nouveau[0]) ? null : m.Nouveau[0];
                }
                try { t.Save(); }
                catch (Exception e) when (t is TagLib.Asf.File asf && (e.StackTrace ?? "").Contains("PreSave"))
                {
                    // WMA dont une pochette est mal formée : TagLib plante en la relisant avant d'écrire (rien n'a encore été écrit).
                    // On écrit l'en-tête ASF directement, sans relire les pochettes : elles sont recopiées telles quelles, le son n'est pas touché.
                    SauverAsfSansLirePochettes(asf);
                }
            }
        }

        static void SauverAsfSansLirePochettes(TagLib.Asf.File f)
        {
            var tag = (TagLib.Asf.Tag)f.GetTag(TagLib.TagTypes.Asf);
            if (tag == null) throw new IOException("pas de tag WMA");
            f.Mode = TagLib.File.AccessMode.Write;
            try
            {
                var h = new TagLib.Asf.HeaderObject(f, 0);
                h.AddUniqueObject(tag.ContentDescriptionObject);
                h.AddUniqueObject(tag.ExtendedContentDescriptionObject);
                h.Extension.AddUniqueObject(tag.MetadataLibraryObject);
                var rendu = h.Render();
                f.Insert(rendu, 0, (long)h.OriginalSize);
            }
            finally { f.Mode = TagLib.File.AccessMode.Closed; }
        }

        static string[] Lire(TagLib.Tag tag, string champ) =>
            champ == "ARTISTE" ? (tag.Performers ?? new string[0])
            : champ == "ARTISTE_ALBUM" ? (tag.AlbumArtists ?? new string[0])
            : champ == "TITRE" ? new[] { tag.Title ?? "" }
            : new[] { tag.Album ?? "" };
    }

    /// <summary>Journal TSV écrit et vidé sur disque à chaque ligne.</summary>
    class Journal : IDisposable
    {
        readonly FileStream fs; readonly StreamWriter w;
        public Journal(string chemin)
        {
            fs = new FileStream(chemin, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
            w = new StreamWriter(fs, new UTF8Encoding(true));
        }
        public void Ecrire(params string[] champs)
        {
            w.WriteLine(string.Join("\t", champs.Select(c => (c ?? "").Replace("\t", " ").Replace("\r", " ").Replace("\n", " "))));
            w.Flush(); fs.Flush(true);
        }
        public void Dispose() { w.Dispose(); }
    }
}
