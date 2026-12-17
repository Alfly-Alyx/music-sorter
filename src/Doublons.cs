using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RangeurMusique
{
    /// <summary>
    /// Doublons de moindre qualité : même artiste + même titre + même durée (à 2 s près).
    /// On garde la meilleure version, et en plus la meilleure copie lisible par l'autoradio
    /// (MP3 d'abord, sinon AAC .m4a ou WMA ; jusqu'à 320 kb/s et 48 kHz : ce que lisent la plupart des autoradios en USB).
    /// Ne sont proposés que les albums en double (même album ailleurs) et les morceaux isolés :
    /// un morceau qui est aussi sur un best-of ou une compilation reste, pour ne pas trouer les albums.
    /// </summary>
    public static class Doublons
    {
        public class Decision { public Fichier Fichier, Garde; public Qualite.Info Q, QGarde; }

        /// <summary>Pour les tests : qualités lues dans un fichier (sortie de ffprobe) au lieu des fichiers.</summary>
        public static Dictionary<string, Qualite.Info> QualitesImposees;

        static readonly Regex RxGenerique = new Regex(@"^(cdimage|cd image|track|piste|plage|untitled|unknown|inconnu|audio|titre|sans titre|bonus|intro|outro|interlude)( ?\d+)?$");
        static readonly Regex RxNumTete = new Regex(@"^(\d+\s+)+");

        public static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var d = s.Normalize(NormalizationForm.FormKD);
            var sb = new StringBuilder(d.Length);
            foreach (var c in d)
            {
                if (c >= 128) continue;
                var l = char.ToLowerInvariant(c);
                sb.Append((l >= 'a' && l <= 'z') || (l >= '0' && l <= '9') ? l : ' ');
            }
            return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        }
        static string CleArtiste(Fichier f)
        {
            var a = Norm(!string.IsNullOrWhiteSpace(f.TagArtisteAlbum) ? f.TagArtisteAlbum : f.TagArtiste);
            return a.StartsWith("the ") ? a.Substring(4) : a;
        }
        static string CleTitre(Fichier f)
        {
            var t = Analyse.TitreSansPrefixe(f, !string.IsNullOrWhiteSpace(f.TagTitre) ? f.TagTitre : Path.GetFileNameWithoutExtension(f.Nom));
            return RxNumTete.Replace(Norm(t), "");
        }

        static Qualite.Info Lire(Fichier f)
        {
            if (QualitesImposees != null) return QualitesImposees.TryGetValue(f.Rel.Replace('\\', '/'), out var q) ? q : null;
            try { return Qualite.Lire(f.Chemin); } catch { return null; }
        }

        // plus grand = meilleur : sans perte (bits, fréquence), sinon débit
        static (int, int, int, int) Rang(Qualite.Info q) => q.SansPerte ? (1, q.Bits, q.Frequence, 0) : (0, 0, 0, q.Debit);
        static int Pref(Fichier f)
        {
            switch (f.Ext.ToLowerInvariant()) { case ".flac": return 5; case ".m4a": return 4; case ".aif": case ".aiff": return 3; case ".wav": return 2; default: return 0; }
        }
        public static bool LisibleAutoradio(Fichier f, Qualite.Info q)
        {
            var e = f.Ext.ToLowerInvariant();
            return !q.SansPerte && !q.Pro && (e == ".mp3" || e == ".m4a" || e == ".wma") && (q.Codec == "MP3" || q.Codec == "AAC" || q.Codec == "WMA")
                && q.Debit <= 330 && q.Frequence > 0 && q.Frequence <= 48000;
        }

        /// <summary>Copies gardées pour l'autoradio (copie -> meilleure version), remplies par Chercher.</summary>
        public static Dictionary<Fichier, Fichier> Autoradio = new Dictionary<Fichier, Fichier>();
        /// <summary>Qualités lues par le dernier Chercher.</summary>
        public static Dictionary<Fichier, Qualite.Info> Qualites = new Dictionary<Fichier, Qualite.Info>();

        /// <summary>Même qualité : deux sans perte de mêmes bits et fréquence, ou deux compressés à moins de 10 % de débit
        /// (190 et 191 kb/s, c'est le même fichier encodé pareil).</summary>
        public static bool Equivalent(Qualite.Info a, Qualite.Info b)
        {
            if (a.SansPerte != b.SansPerte) return false;
            if (a.SansPerte) return a.Bits == b.Bits && a.Frequence == b.Frequence;
            var hi = Math.Max(a.Debit, b.Debit); var lo = Math.Min(a.Debit, b.Debit);
            return lo * 1.1 >= hi;
        }

        /// <summary>La meilleure ; à qualité équivalente : format préféré (FLAC…), déjà bien rangé, dossier le plus complet,
        /// nom de dossier le plus simple (sans « (Copie 2) », « [PMEDIA] »…), puis ordre alphabétique.</summary>
        static Fichier Choisir(List<Fichier> l, Dictionary<Fichier, Qualite.Info> q, ILookup<string, Fichier> parDossier, Func<Fichier, bool> dejaRange)
        {
            if (l.Count == 0) return null;
            var top = l.OrderByDescending(f => Rang(q[f])).First();
            return l.Where(f => Equivalent(q[f], q[top]))
                .OrderByDescending(Pref).ThenByDescending(f => dejaRange != null && dejaRange(f)).ThenByDescending(f => parDossier[f.DossierRel].Count())
                .ThenBy(f => f.DossierRel.Length).ThenBy(f => f.Rel, StringComparer.Ordinal).First();
        }

        public static List<Decision> Chercher(List<Fichier> fichiers, IProgress<string> progres, Func<Fichier, bool> dejaRange = null)
        {
            Autoradio = new Dictionary<Fichier, Fichier>();
            var audio = fichiers.Where(f => f.EstAudio).ToList();
            var parDossier = audio.ToLookup(f => f.DossierRel, StringComparer.OrdinalIgnoreCase);
            var rep = audio.GroupBy(f => f.DossierRel.ToLowerInvariant() + "\u0001" + CleTitre(f)).ToDictionary(g => g.Key, g => g.Count());
            var parCle = new Dictionary<string, List<Fichier>>();
            foreach (var f in audio)
            {
                var a = CleArtiste(f); var t = CleTitre(f);
                if (a.Length == 0 || t.Length == 0) continue;
                // titre générique (« CDImage », « Track 1 ») ou répété dans un même dossier : non comparé
                if (RxGenerique.IsMatch(t) || rep[f.DossierRel.ToLowerInvariant() + "\u0001" + t] >= 3) continue;
                var k = a + "\u0001" + t + (Qualite.EstDsd(f.Ext.ToLowerInvariant()) ? "\u0001dsd" : ""); // le DSD ne se compare pas au PCM : jamais doublon l'un de l'autre
                if (!parCle.TryGetValue(k, out var l)) parCle[k] = l = new List<Fichier>();
                l.Add(f);
            }
            var q = new Dictionary<Fichier, Qualite.Info>();
            var aLire = parCle.Values.Where(l => l.Count > 1).SelectMany(l => l).ToList();
            int n = 0;
            foreach (var f in aLire)
            {
                if (++n % 50 == 0) progres?.Report($"Qualité des morceaux en plusieurs exemplaires {n} / {aLire.Count}");
                var i = Lire(f); if (i != null && i.Duree > 0) q[f] = i;
            }
            Qualites = q;
            var candidats = new Dictionary<Fichier, Fichier>(); // moins bon -> version gardée
            foreach (var l0 in parCle.Values.Where(l => l.Count > 1))
            {
                var l = l0.Where(q.ContainsKey).OrderBy(f => q[f].Duree).ThenBy(f => f.Rel, StringComparer.Ordinal).ToList();
                if (l.Count < 2) continue;
                var paquets = new List<List<Fichier>>(); var cur = new List<Fichier> { l[0] };
                for (int i = 1; i < l.Count; i++)
                {
                    if (Math.Abs(q[l[i]].Duree - q[cur[cur.Count - 1]].Duree) <= 2) cur.Add(l[i]);
                    else { paquets.Add(cur); cur = new List<Fichier> { l[i] }; }
                }
                paquets.Add(cur);
                foreach (var g in paquets.Where(p => p.Count > 1))
                {
                    var garde = Choisir(g, q, parDossier, dejaRange);
                    var compat = g.Where(f => LisibleAutoradio(f, q[f])).ToList();
                    var mp3 = compat.Where(f => q[f].Codec == "MP3").ToList();
                    var auto = Choisir(mp3.Count > 0 ? mp3 : compat, q, parDossier, dejaRange);
                    if (auto != null && auto != garde) Autoradio[auto] = garde;
                    foreach (var f in g) if (f != garde && f != auto) candidats[f] = garde;
                }
            }
            // par dossier : albums en double et morceaux isolés seulement
            var res = new List<Decision>();
            foreach (var d in candidats.Keys.GroupBy(f => f.DossierRel, StringComparer.OrdinalIgnoreCase))
            {
                var tous = parDossier[d.Key].Count();
                var sup = d.ToList();
                var autre = sup.GroupBy(f => candidats[f].DossierRel, StringComparer.OrdinalIgnoreCase).Max(x => x.Count());
                var nomDossier = d.Key.Length == 0 ? "" : Path.GetFileName(d.Key);
                bool albumEnDouble = tous >= 3 && sup.Count >= 0.8 * tous && autre >= 0.8 * sup.Count;
                bool isole = tous <= 2 || sup.Count == tous || nomDossier.Equals("inconnu", StringComparison.OrdinalIgnoreCase);
                if (!albumEnDouble && !isole) continue;
                foreach (var f in sup) res.Add(new Decision { Fichier = f, Garde = candidats[f], Q = q[f], QGarde = q[candidats[f]] });
            }
            return res;
        }

        /// <summary>Qualités au format des tests : chemin relatif \t sans perte \t bits \t fréquence \t débit \t durée \t codec \t pro</summary>
        public static void ChargerQualites(string fichier)
        {
            QualitesImposees = new Dictionary<string, Qualite.Info>(StringComparer.OrdinalIgnoreCase);
            foreach (var ligne in File.ReadAllLines(fichier, Encoding.UTF8))
            {
                var c = ligne.Split('\t'); if (c.Length < 8) continue;
                QualitesImposees[c[0]] = new Qualite.Info { SansPerte = c[1] == "1", Bits = int.Parse(c[2]), Frequence = int.Parse(c[3]), Debit = int.Parse(c[4]),
                    Duree = double.Parse(c[5], CultureInfo.InvariantCulture), Codec = c[6], Pro = c[7] == "1" };
            }
        }
    }
}
