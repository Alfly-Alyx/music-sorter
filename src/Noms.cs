using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RangeurMusique
{
    /// <summary>Normalisation, nettoyage et lecture des noms (dossiers, fichiers, tags).</summary>
    public static class Noms
    {
        public static readonly char SepC = System.IO.Path.DirectorySeparatorChar;
        public static readonly string Sep = SepC.ToString();

        public static readonly HashSet<string> ExtAudio = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".flac", ".m4a", ".m4b", ".mp4", ".aac", ".ogg", ".oga", ".opus", ".wma", ".wav", ".aif", ".aiff", ".aifc",
          ".ape", ".wv", ".mpc", ".dsf", ".dff", ".mka", ".tta", ".alac", ".mp2", ".ofr", ".spx" };

        static readonly HashSet<string> Reserves = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9" };

        public static bool EstAudio(string ext) => ExtAudio.Contains(ext ?? "");

        /// <summary>Clé de comparaison : sans accents, sans casse, sans ponctuation, sans « The » initial.</summary>
        public static string Cle(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            s = s.Replace("&", " and ").Replace("+", " and ");
            var d = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (var c in d)
            {
                var cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.NonSpacingMark) continue;
                sb.Append(char.ToLowerInvariant(c));
            }
            var r = sb.ToString().Trim();
            if (r.StartsWith("the ")) r = r.Substring(4);
            if (r.StartsWith("les ") && r.Length > 6) { /* garder : « Les Ogres » ≠ « Ogres » */ }
            var o = new StringBuilder(r.Length);
            foreach (var c in r) if (char.IsLetterOrDigit(c)) o.Append(c);
            return o.ToString();
        }

        /// <summary>Clé d'artiste : retire « feat. X », « ft. X ».</summary>
        public static string CleArtiste(string s) => Cle(SansFeat(s));

        static readonly Regex RxFeat = new Regex(@"\s*[\(\[]?\s*\b(feat\.?|ft\.?|featuring)\s+.*$", RegexOptions.IgnoreCase);
        public static string SansFeat(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return s;
            var r = RxFeat.Replace(s, "").Trim();
            return r.Length == 0 ? s.Trim() : r;
        }

        /// <summary>Majuscule au début de chaque mot écrit tout en minuscules (« hooray for boobies » → « Hooray For Boobies »).
        /// Les mots qui ont déjà une majuscule (AC/DC, iTunes, MCFLY) ne sont pas touchés. Sert aux noms de dossiers et à la correction des tags artiste/album.</summary>
        static readonly HashSet<string> MotsMinuscules = new HashSet<string>(StringComparer.Ordinal) { "feat.", "feat", "ft.", "ft", "featuring", "vs.", "vs", "x" };
        public static string Majuscules(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return s;
            var mots = s.Split(' ');
            for (int i = 0; i < mots.Length; i++)
            {
                var m = mots[i];
                if (m.Length == 0 || m.Any(char.IsUpper) || MotsMinuscules.Contains(m.Trim('(', ')', '[', ']'))) continue;
                int j = 0;
                while (j < m.Length && !char.IsLetterOrDigit(m[j])) j++;
                if (j < m.Length && char.IsLetter(m[j]))
                    mots[i] = m.Substring(0, j) + char.ToUpper(m[j], CultureInfo.CurrentCulture) + m.Substring(j + 1);
            }
            return string.Join(" ", mots);
        }

        static readonly Regex RxZeros = new Regex(@"^0+\s*[-–._]\s*");
        /// <summary>« 00 - Stan.m4a » → « Stan.m4a » (numéro de piste vide). Les vrais numéros (01, 02…) sont gardés.</summary>
        public static string SansZeros(string nomFichier)
        {
            var ext = System.IO.Path.GetExtension(nomFichier);
            var b = System.IO.Path.GetFileNameWithoutExtension(nomFichier);
            var r = RxZeros.Replace(b, "").Trim();
            return r.Length == 0 ? nomFichier : r + ext;
        }

        // Dans un titre : au moins deux zéros et un tiret entouré d'espaces (« 0.0.7 (Shanty Town) », « 00:30 » ou « 0 - 60 » sont de vrais titres)
        static readonly Regex RxZerosTitre = new Regex(@"^\s*0{2,}\s+[-–]\s+(?=\S)");

        /// <summary>« 00 - Artiste - Titre » → « Artiste - Titre » (titre enregistré dans les tags).</summary>
        public static string TitreSansZeros(string titre) => titre == null ? null : RxZerosTitre.Replace(titre, "");

        // ---------- Noms Windows ----------

        /// <summary>Rend un nom utilisable comme dossier ou fichier Windows (caractères interdits, points finaux, noms réservés).</summary>
        public static string NomSur(string s, int max = 150)
        {
            if (string.IsNullOrWhiteSpace(s)) return "_";
            s = s.Replace(": ", " - ").Replace(":", "-").Replace("/", "-").Replace("\\", "-").Replace("|", "-")
                 .Replace("\"", "'").Replace("?", "").Replace("*", "").Replace("<", "(").Replace(">", ")");
            var sb = new StringBuilder();
            foreach (var c in s) if (c >= 32 && c != 127) sb.Append(c);
            s = Regex.Replace(sb.ToString(), @"\s{2,}", " ").Trim();
            if (s.Length > max) s = s.Substring(0, max).Trim();
            s = s.TrimEnd('.', ' ');
            if (s.Length == 0) s = "_";
            var baseNom = s.Split('.')[0];
            if (Reserves.Contains(baseNom)) s = s + "_";
            return s;
        }

        // ---------- Disques ----------

        static readonly Regex RxDisqueFin = new Regex(@"[\s\-_,:]*[\(\[\{]?\s*(?:CD|Disc|Disk|Disque|Disco|Vol(?:ume)?\.?\s*CD)\s*[-_.#]?\s*(\d{1,2})(?:\s*(?:of|sur|/)\s*\d{1,2})?\s*[\)\]\}]?\s*$", RegexOptions.IgnoreCase);
        static readonly Regex RxDisqueDebut = new Regex(@"^\s*[\(\[]?(?:CD|Disc|Disk|Disque)\s*[-_.#]?\s*(\d{1,2})[\)\]]?\s*(?:[-–:_]\s*|\s+)(.+)$", RegexOptions.IgnoreCase);
        static readonly Regex RxDossierDisque = new Regex(@"^\s*[\(\[]?(?:CD|Disc|Disk|Disque|Disco|Side|Face)\s*[-_.#]?\s*(\d{1,2}|[A-D])[\)\]]?\s*(?:\[[^\]]*\]|\([^\)]*\))?\s*$", RegexOptions.IgnoreCase);
        static readonly Regex RxDossierFormat = new Regex(@"^\s*[\(\[]?(FLAC|MP3|M4A|AAC|ALAC|WAV|WAVE|AIFF?|OGG|OPUS|WMA|APE|WV|WAVPACK|TTA|MPC|OFR|MKA|DSD|DSF|DFF|SACD|HI-?RES|24[\s\-]?BIT|16[\s\-]?BIT)(?:[\s\-_]*\d{2,3}(?:\s*kbps|k)?)?(?:[\s\-_]*(?:\d{2,3}(?:[.,]\d)?\s*k?hz|CBR|VBR|V0|V2))?[\)\]]?\s*$", RegexOptions.IgnoreCase);

        /// <summary>Retire un repère de disque en fin ou début de nom d'album (« Let Go CD 1 », « Greatest Hits Disc 1 », « CD 2 - Acoustic Hits »).</summary>
        public static string RetirerDisque(string album, out int disque)
        {
            disque = 0;
            if (string.IsNullOrWhiteSpace(album)) return album;
            var m = RxDisqueFin.Match(album);
            if (m.Success && m.Index > 0)
            {
                var reste = album.Substring(0, m.Index).Trim().TrimEnd('-', ',', ':', '_').Trim();
                if (reste.Length > 0) { disque = int.Parse(m.Groups[1].Value); return reste; }
            }
            m = RxDisqueDebut.Match(album);
            if (m.Success) { disque = int.Parse(m.Groups[1].Value); return m.Groups[2].Value.Trim(); }
            return album.Trim();
        }

        public static bool EstDossierDisque(string nom, out int disque)
        {
            disque = 0;
            var m = RxDossierDisque.Match(nom ?? "");
            if (!m.Success) return false;
            var v = m.Groups[1].Value;
            disque = char.IsLetter(v[0]) ? char.ToUpperInvariant(v[0]) - 'A' + 1 : int.Parse(v);
            return true;
        }

        public static bool EstDossierFormat(string nom) => RxDossierFormat.IsMatch(nom ?? "");

        static readonly Regex RxGenere = new Regex(@"^(folder\.jpg|albumartsmall\.jpg|albumart_\{[0-9a-f-]+\}_(small|large)\.jpg|thumbs\.db|ehthumbs\.db|desktop\.ini|\.ds_store|\._.*)$", RegexOptions.IgnoreCase);
        /// <summary>Fichier créé automatiquement par Windows / le Lecteur Windows Media / macOS (pochettes en cache, Thumbs.db, .DS_Store…), recréé tout seul au besoin.</summary>
        public static bool EstFichierGenere(string nom) => RxGenere.IsMatch(nom ?? "");

        static readonly HashSet<string> Generiques = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "inconnu", "album inconnu", "artiste inconnu", "unknown", "unknown album", "unknown artist", "sans titre", "untitled",
          "new folder", "nouveau dossier", "music", "musique", "ma musique", "my music", "divers", "misc", "various", "singles", "single", "titres isolés" };

        public static bool EstGenerique(string nom) => string.IsNullOrWhiteSpace(nom) || Generiques.Contains(nom.Trim()) || Cle(nom).Length == 0;

        // ---------- Nettoyage des noms de dossiers ----------

        static readonly Regex RxGroupeTechnique = new Regex(@"\s*[\[\(\{][^\]\)\}]*\b(flac|mp3|aac|m4a|alac|wav|ogg|opus|wma|ape|wv|wavpack|tta|mpc|ofr|mka|dsd|dsf|dff|sacd|vbr|cbr|kbps|\d{3}\s*k|\d{3}|24\s*bit|16\s*bit|hi-?res|web|cd-?rip|vinyl-?rip|channel neo|torrent|lossless|v0|v2)\b[^\]\)\}]*[\]\)\}]", RegexOptions.IgnoreCase);
        static readonly Regex RxMotTechniqueFin = new Regex(@"(\s+|[\-_])(flac|mp3|aac|m4a|alac|wav|ogg|320|256|192|128|v0|vbr|cbr|lossless|web)\s*$", RegexOptions.IgnoreCase);
        static readonly Regex RxAnneeDebut = new Regex(@"^\s*[\[\(]?((?:19|20)\d{2})[\]\)]?\s*(?:[-–_.]\s*|\s+)(.+)$");
        static readonly Regex RxAnneeFin = new Regex(@"\s*[\[\(]((?:19|20)\d{2})(?:\s*[-–]\s*(?:19|20)?\d{2})?[\]\)]\s*$");
        static readonly Regex RxAnneeMilieu = new Regex(@"\s+[-–]\s+(?:19|20)\d{2}\s+[-–]\s+");
        static readonly Regex RxDiscographie = new Regex(@"\s*[-–_]?\s*\b(studio\s+)?(discography|discographie|discografia|complete\s+discography|collection|anthology)\b.*$", RegexOptions.IgnoreCase);
        static readonly Regex RxNbCd = new Regex(@"\s*[\[\(]?\b\d\s*CD'?s?\b[\]\)]?", RegexOptions.IgnoreCase);

        /// <summary>Nettoie un nom de dossier pour en tirer un nom d'album ou d'artiste lisible.</summary>
        public static string NettoyerDossier(string nom)
        {
            if (string.IsNullOrWhiteSpace(nom)) return nom;
            var s = nom.Replace('_', ' ').Trim();
            for (int i = 0; i < 4; i++)
            {
                var avant = s;
                s = RxGroupeTechnique.Replace(s, "").Trim();
                s = RxMotTechniqueFin.Replace(s, "").Trim();
                s = RxNbCd.Replace(s, "").Trim();
                var m = RxAnneeFin.Match(s); if (m.Success && m.Index > 0) s = s.Substring(0, m.Index).Trim();
                m = RxAnneeDebut.Match(s); if (m.Success) s = m.Groups[2].Value.Trim();
                // uploader en fin après un groupe technique déjà retiré : « Gold (2020) [FLAC] 88 » -> « Gold 88 » : on retire un dernier mot sans espace s'il suit une année retirée
                if (s == avant) break;
            }
            s = RxAnneeMilieu.Replace(s, " - ");
            s = Regex.Replace(s, @"\s{2,}", " ").Trim().Trim('-', '.', ' ');
            return s.Length == 0 ? nom.Trim() : s;
        }

        static readonly System.Text.RegularExpressions.Regex RxFormatColle = new System.Text.RegularExpressions.Regex(@"(?<=[a-z0-9\)\]])(FLAC|MP3|WAV|AIFF|ALAC)$");
        static readonly Regex RxMotFormat = new Regex(@"(?<![\w])(flac|mp3|wav|aiff?|alac|m4a|aac|ogg|wma|wavpack|dsd|dsf|dff|sacd|lossless|hi-?res|\d{2,3}\s*kbps|kbps|\d{2}\s*-?\s*bit|vbr|cbr|320|256|192)(?![\w])", RegexOptions.IgnoreCase);
        /// <summary>Retire les mentions de format (« [FLAC] », « Mp3 320 », « DecideWAV ») d'un nom d'album.</summary>
        static readonly Regex RxEditionFin = new Regex(@"\s*[\(\[][^\)\]]*[\)\]]\s*$");
        /// <summary>Album sans la précision d'édition entre parenthèses / crochets à la fin (« Grand National (Bonus Disc) » → « Grand National »).</summary>
        public static string SansEdition(string album)
        {
            if (string.IsNullOrWhiteSpace(album)) return album;
            var s = album;
            for (int k = 0; k < 3; k++) { var r = RxEditionFin.Replace(s, "").Trim(); if (r == s || r.Length == 0) break; s = r; }
            return s;
        }

        public static string RetirerFormat(string nom)
        {
            if (string.IsNullOrWhiteSpace(nom)) return nom;
            var s = nom.Trim();
            for (int i = 0; i < 3; i++)
            {
                var avant = s;
                s = RxGroupeTechnique.Replace(s, "").Trim();
                s = RxMotTechniqueFin.Replace(s, "").Trim();
                s = RxFormatColle.Replace(s, "").Trim();
                s = RxMotFormat.Replace(s, " ").Trim();
                if (s == avant) break;
            }
            s = Regex.Replace(s, @"\s{2,}", " ").Trim().TrimEnd('-', '_', ' ');
            return s.Length == 0 ? nom.Trim() : s;
        }

        public static string NettoyerArtisteDossier(string nom)
        {
            var s = NettoyerDossier(nom);
            var r = RxDiscographie.Replace(s, "").Trim().Trim('-', ' ');
            return r.Length == 0 ? s : r;
        }

        /// <summary>« Artiste - Album » dans un seul nom de dossier. Retourne false si pas de séparateur.</summary>
        public static bool CouperArtisteAlbum(string nom, out string artiste, out string album)
        {
            artiste = album = null;
            if (string.IsNullOrWhiteSpace(nom)) return false;
            var s = nom.Replace('_', ' ');
            int i = s.IndexOf(" - ", StringComparison.Ordinal);
            if (i < 0) i = s.IndexOf(" – ", StringComparison.Ordinal);
            if (i <= 0) return false;
            artiste = s.Substring(0, i).Trim();
            album = s.Substring(i + 3).Trim();
            // « Bonobo - 2003 - Pick Up »
            var m = RxAnneeDebut.Match(album); if (m.Success) album = m.Groups[2].Value.Trim();
            if (artiste.Length == 0 || album.Length == 0) return false;
            return true;
        }

        // ---------- Noms de fichiers ----------

        static readonly Regex RxPisteSep = new Regex(@"^\s*(\d{1,3})\s*(?:[-._)]|\s-\s)\s*(.+)$");
        static readonly Regex RxPisteEspace = new Regex(@"^\s*(\d{2})\s+(.+)$");
        static readonly Regex RxBruitTitre = new Regex(@"\s*[\(\[](official|officiel|lyrics?|paroles|audio|video|vid[ée]o|clip|hd|hq|4k|visualizer|music video)[^\)\]]*[\)\]]", RegexOptions.IgnoreCase);

        /// <summary>Lit « 01 - Artiste - Titre », « 01. Titre », « Artiste - Titre »…</summary>
        public static void LireNomFichier(string nomSansExt, out int piste, out string artiste, out string titre)
        {
            piste = 0; artiste = null; titre = null;
            if (string.IsNullOrWhiteSpace(nomSansExt)) return;
            var s = nomSansExt.Replace('_', ' ').Trim();
            var m = RxPisteSep.Match(s);
            if (!m.Success) m = RxPisteEspace.Match(s);
            if (m.Success)
            {
                int p = int.Parse(m.Groups[1].Value);
                if (p > 0 && p < 200) { piste = p; s = m.Groups[2].Value.Trim(); }
            }
            var parts = s.Split(new[] { " - ", " – " }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            // « 2 - Twine - 1. Walk » : une partie numérique devant = disque déjà lu, on la saute
            while (parts.Count > 2 && Regex.IsMatch(parts[0], @"^\d{1,2}$")) parts.RemoveAt(0);
            if (parts.Count >= 2)
            {
                artiste = parts[0];
                titre = parts[parts.Count - 1];
                var m2 = RxPisteSep.Match(titre);
                if (m2.Success && piste == 0) { int p = int.Parse(m2.Groups[1].Value); if (p > 0 && p < 200) { piste = p; titre = m2.Groups[2].Value.Trim(); } }
                if (Regex.IsMatch(artiste, @"^\d+$")) artiste = null;
            }
            else titre = s;
            if (titre != null) titre = RxBruitTitre.Replace(titre, "").Trim();
            if (string.IsNullOrWhiteSpace(titre)) titre = null;
        }

        /// <summary>Valeur la plus fréquente (par clé), avec l'orthographe la plus fréquente pour cette clé.</summary>
        public static string PlusFrequent(IEnumerable<string> valeurs, Func<string, string> cle, out int nb, out int nbCles)
        {
            nb = 0; nbCles = 0;
            var liste = valeurs.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();
            if (liste.Count == 0) return null;
            var groupes = liste.GroupBy(cle).Where(g => g.Key.Length > 0).OrderByDescending(g => g.Count()).ToList();
            if (groupes.Count == 0) return null;
            nbCles = groupes.Count;
            nb = groupes[0].Count();
            return groupes[0].GroupBy(v => v).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
        }

        /// <summary>Deux noms désignent-ils la même chose (égaux ou l'un contient l'autre, une fois nettoyés) ?</summary>
        public static bool Concordent(string a, string b)
        {
            var ka = Cle(NettoyerDossier(RetirerDisque(a, out _)));
            var kb = Cle(NettoyerDossier(RetirerDisque(b, out _)));
            if (ka.Length == 0 || kb.Length == 0) return true;
            if (ka == kb) return true;
            if (Math.Min(ka.Length, kb.Length) >= 4 && (ka.Contains(kb) || kb.Contains(ka))) return true;
            return false;
        }
    }
}
