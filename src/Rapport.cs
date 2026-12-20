using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RangeurMusique
{
    public static class Rapport
    {
        public static string NomStatut(Statut s)
        {
            switch (s)
            {
                case Statut.Range: return "Déjà rangé";
                case Statut.ADeplacer: return "À déplacer";
                case Statut.AVerifier: return "À vérifier";
                default: return "Infos manquantes";
            }
        }

        public static string ResumeAnalyse(Analyse a)
        {
            var g = a.Groupes;
            int nAudio = a.Fichiers.Count(f => f.EstAudio);
            return $"{a.Fichiers.Count} fichiers dont {nAudio} morceaux, {g.Count} albums trouvés : " +
                   $"{g.Count(x => x.Statut == Statut.Range)} déjà rangés, {g.Count(x => x.Statut == Statut.ADeplacer)} à déplacer, " +
                   $"{g.Count(x => x.Statut == Statut.AVerifier)} à vérifier, {g.Count(x => x.Statut == Statut.InfosManquantes)} sans infos." +
                   (a.Erreurs.Count > 0 ? $" {a.Erreurs.Count} éléments illisibles." : "");
        }

        public static string ResumePlan(Plan p)
        {
            var dep = p.Deplacements.ToList();
            int audio = dep.Count(o => o.Fichier.EstAudio);
            return $"{dep.Count} fichiers à déplacer ({audio} morceaux, {dep.Count - audio} pochettes/annexes), " +
                   $"{p.Ops.Count(o => o.Type == TypeOp.DejaEnPlace)} déjà en place, " +
                   $"{p.Ops.Count(o => o.Type == TypeOp.DoublonIdentique)} doublons identiques laissés en place, " +
                   $"{p.Ops.Count(o => o.Type == TypeOp.Ignore && (o.Raison ?? "").StartsWith("Un fichier différent"))} laissés en place car un fichier différent du même nom est déjà à l'arrivée, " +
                   $"{p.Ops.Count(o => o.Type == TypeOp.Ignore)} laissés en place au total, " +
                   $"{dep.Count(o => o.Doublon && o.Fichier.EstAudio)} doublons de moindre qualité envoyés dans {(p.DossierDoublons ?? "—")} (avec {dep.Count(o => o.Doublon && !o.Fichier.EstAudio)} annexes), " +
                   $"{dep.Count(o => o.MisDeCote && !o.Doublon)} pochettes en cache / fichiers système en trop mis de côté dans {Analyse.DossierInterne}\\Mis de côté, " +
                   $"{p.DossiersVidesExistants.Count} dossiers déjà vides à supprimer, " +
                   $"{p.DossiersRenommes.Count} dossiers renommés (majuscules), {dep.Count(o => o.Fichier.EstAudio && !string.Equals(Path.GetFileName(o.Source), Path.GetFileName(o.Cible), StringComparison.Ordinal))} fichiers renommés, " +
                   $"{p.Tags.Where(t => t.Champ != "TITRE").Select(t => t.Op).Distinct().Count()} morceaux dont les tags artiste/album seront mis en accord, " +
                   $"{p.Tags.Count(t => t.Champ == "TITRE")} titres (tags) sans leur « 00 - », " +
                   $"{p.Wav.Count(w => !w.Flac && !w.Structure)} WAV aux tags réparés, {p.Wav.Count(w => w.Flac)} WAV convertis en FLAC (originaux dans {(p.DossierOriginauxWav ?? "—")}), " +
                   $"{p.Wav.Count(w => w.Structure)} fichiers à la structure abîmée réécrits au propre (originaux dans {(p.DossierOriginauxStructure ?? "—")}), {p.Ops.Count(o => o.Fichier?.StructAbime != null)} fichiers au son abîmé signalés. Aucun fichier supprimé ni écrasé.";
        }

        public static string Texte(Analyse a, Plan p)
        {
            var sb = new StringBuilder();
            sb.AppendLine("MUSIC SORTER — rapport du " + DateTime.Now.ToString("dd/MM/yyyy HH:mm"));
            sb.AppendLine("Bibliothèque : " + a.Racine);
            if (p != null) sb.AppendLine("Destination : " + p.Destination);
            sb.AppendLine();
            sb.AppendLine(ResumeAnalyse(a));
            if (p != null) { sb.AppendLine("SIMULATION : " + ResumePlan(p)); }
            sb.AppendLine();
            foreach (var st in new[] { Statut.AVerifier, Statut.InfosManquantes, Statut.ADeplacer, Statut.Range })
            {
                var l = a.Groupes.Where(g => g.Statut == st).OrderBy(g => g.DossierRel, StringComparer.OrdinalIgnoreCase).ToList();
                if (l.Count == 0) continue;
                sb.AppendLine($"=== {NomStatut(st).ToUpperInvariant()} ({l.Count}) ===");
                foreach (var g in l)
                {
                    var vers = g.NePasToucher ? "(laissé en place)" : (g.ArtisteFinal ?? g.Choix.Artiste) + "\\" + (g.AlbumFinal ?? g.Choix.Album);
                    sb.AppendLine($"- {g.DossierActuelAffiche}  [{g.Pistes.Count} morceaux]  ->  {vers}");
                    foreach (var c in g.Candidats) sb.AppendLine($"      possible : {c}");
                    if (g.Remarques.Count > 0) sb.AppendLine("      " + g.Description);
                }
                sb.AppendLine();
            }
            if (p != null)
            {
                if (p.Avertissements.Count > 0)
                {
                    sb.AppendLine("=== ALBUMS RÉUNIS / AVERTISSEMENTS ===");
                    foreach (var x in p.Avertissements.Distinct()) sb.AppendLine("- " + x);
                    sb.AppendLine();
                }
                if (p.DossiersRenommes.Count > 0)
                {
                    sb.AppendLine("=== DOSSIERS RENOMMÉS (MAJUSCULES) ===");
                    foreach (var (an, nv) in p.DossiersRenommes) sb.AppendLine($"{Rel(p.Destination, an)}  ->  {Path.GetFileName(nv)}");
                    sb.AppendLine();
                }
                var titres = p.Tags.Where(t => t.Champ == "TITRE").ToList();
                if (titres.Count > 0)
                {
                    sb.AppendLine("=== « 00 - » RETIRÉ DU TITRE (tag du fichier, pas son nom) ===");
                    foreach (var t in titres) sb.AppendLine($"{Rel(p.Racine, t.Op.Source)}  « {t.AvantTexte} »  ->  « {t.ApresTexte} »");
                    sb.AppendLine();
                }
                if (p.Tags.Count > titres.Count)
                {
                    sb.AppendLine("=== TAGS ARTISTE / ALBUM MIS EN ACCORD (majuscules, orthographe retenue, album des copains) ===");
                    foreach (var t in p.Tags.Where(x => x.Champ != "TITRE")) sb.AppendLine($"{Rel(p.Racine, t.Op.Source)}  [{NomChamp(t.Champ)}]  « {t.AvantTexte} »  ->  « {t.ApresTexte} »");
                    sb.AppendLine();
                }
                var dq = p.Deplacements.Where(o => o.Doublon).ToList();
                if (dq.Count > 0)
                {
                    sb.AppendLine($"=== DOUBLONS DE MOINDRE QUALITÉ ({dq.Count(o => o.Fichier.EstAudio)} morceaux, {dq.Sum(o => o.Taille) / 1e9:0.0} Go) envoyés dans {p.DossierDoublons} ===");
                    sb.AppendLine("Gardé : la meilleure version, plus la meilleure copie lisible par l'autoradio (MP3, sinon AAC .m4a / WMA). Albums en double et morceaux isolés seulement : un morceau aussi présent sur un best-of reste.");
                    foreach (var o in dq) sb.AppendLine($"- {Rel(p.Racine, o.Source)}   {o.Raison}");
                    sb.AppendLine();
                }
                if (p.Wav.Count > 0)
                {
                    var rep = p.Wav.Where(w => !w.Flac && !w.Structure).ToList(); var fl = p.Wav.Where(w => w.Flac).ToList();
                    if (rep.Count > 0)
                    {
                        sb.AppendLine($"=== WAV : TAGS RÉPARÉS ({rep.Count} morceaux) ===");
                        sb.AppendLine("Les deux zones de tags (INFO et ID3) reçoivent les mêmes valeurs : pour chaque champ, la plus récente trouvée dans le fichier. Le son n'est pas touché (vérifié). Le WAV d'origine part dans " + p.DossierOriginauxWav + ".");
                        foreach (var w in rep) sb.AppendLine($"- {Rel(p.Racine, w.Op.Source)}   {w.Raison}");
                        sb.AppendLine();
                    }
                    if (fl.Count > 0)
                    {
                        sb.AppendLine($"=== WAV CONVERTIS EN FLAC ({fl.Count} morceaux, {fl.Sum(w => w.Op.Taille) / 1e9:0.0} Go de WAV) ===");
                        sb.AppendLine("Encodeur officiel FLAC 1.5.0, son vérifié identique au bit près ; tous les tags et la pochette sont repris. Le WAV d'origine part dans " + p.DossierOriginauxWav + ". Relance une simulation ensuite : les dossiers « [WAV] » seront renommés et d'éventuels doublons repérés.");
                        foreach (var w in fl) sb.AppendLine($"- {Rel(p.Racine, w.Op.Source)}  ->  {Rel(p.Destination, w.Final)}   {w.Raison}");
                        sb.AppendLine();
                    }
                }
                var st = p.Wav.Where(w => w.Structure).ToList();
                if (st.Count > 0)
                {
                    sb.AppendLine($"=== STRUCTURE RÉPARÉE ({st.Count} fichiers) ===");
                    sb.AppendLine("Le fichier est réécrit au propre à côté, le son est recopié tel quel et vérifié identique octet pour octet (FLAC : décodage complet), puis l'original part dans " + p.DossierOriginauxStructure + ". Annulable.");
                    foreach (var w in st) sb.AppendLine($"- {Rel(p.Racine, w.Op.Source)}   {w.Raison}");
                    sb.AppendLine();
                }
                var ab = p.Ops.Where(o => o.Fichier?.StructAbime != null).ToList();
                if (ab.Count > 0)
                {
                    sb.AppendLine($"=== SON ABÎMÉ OU NON RÉPARABLE ({ab.Count} fichiers, signalés seulement) ===");
                    sb.AppendLine("Le son lui-même manque ou est corrompu : on ne peut pas le recréer. Ces fichiers ne sont pas réécrits (le reste de leur structure peut l'être). À remplacer par une autre copie si tu en as une.");
                    foreach (var o in ab) sb.AppendLine($"- {Rel(p.Racine, o.Source)}   {o.Fichier.StructAbime}");
                    sb.AppendLine();
                }
                sb.AppendLine("=== DÉPLACEMENTS PRÉVUS ===");
                foreach (var o in p.Deplacements) sb.AppendLine($"{Rel(p.Racine, o.Source)}  ->  {Rel(p.Destination, o.Cible)}");
                sb.AppendLine();
                var dbl = p.Ops.Where(o => o.Type == TypeOp.DoublonIdentique).ToList();
                if (dbl.Count > 0)
                {
                    sb.AppendLine("=== DOUBLONS IDENTIQUES (laissés en place, à supprimer toi-même si tu veux) ===");
                    foreach (var o in dbl) sb.AppendLine("- " + Rel(p.Racine, o.Source) + "   " + o.Raison);
                    sb.AppendLine();
                }
                var ign = p.Ops.Where(o => o.Type == TypeOp.Ignore && !(o.Fichier.Groupe?.NePasToucher ?? false)).ToList();
                if (ign.Count > 0)
                {
                    sb.AppendLine("=== FICHIERS LAISSÉS EN PLACE (hors albums « ne pas toucher ») ===");
                    foreach (var o in ign) sb.AppendLine("- " + Rel(p.Racine, o.Source) + "   (" + o.Raison + ")");
                    sb.AppendLine();
                }
            }
            if (a.Erreurs.Count > 0)
            {
                sb.AppendLine("=== ÉLÉMENTS ILLISIBLES ===");
                foreach (var e in a.Erreurs) sb.AppendLine("- " + e);
            }
            var tagsKo = a.Fichiers.Where(f => f.EstAudio && f.ErreurTag != null).ToList();
            if (tagsKo.Count > 0)
            {
                sb.AppendLine("=== TAGS NON LUS (rangés d'après le nom du fichier/dossier) ===");
                foreach (var f in tagsKo) sb.AppendLine($"- {f.Rel} : {f.ErreurTag}");
            }
            return sb.ToString();
        }

        public static string NomChamp(string c) => c == "ARTISTE" ? "artiste" : c == "ARTISTE_ALBUM" ? "artiste de l'album" : c == "TITRE" ? "titre" : "album";

        public static string Rel(string racine, string chemin)
        {
            if (chemin != null && chemin.StartsWith(racine + Noms.Sep, StringComparison.OrdinalIgnoreCase)) return chemin.Substring(racine.Length + 1);
            return chemin;
        }
    }
}
