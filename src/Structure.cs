using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace RangeurMusique
{
    /// <summary>
    /// Contrôle de la structure des fichiers audio (tous formats) et réparation sans toucher au son.
    /// Règle commune : le fichier réparé est écrit à part, puis vérifié (son identique octet pour octet, ou décodage complet
    /// pour le FLAC ; nouvelle analyse sans défaut). En cas de doute : exception, l'original n'est pas touché.
    /// </summary>
    public static class Structure
    {
        public class Diag
        {
            /// <summary>Défauts que la réparation corrige.</summary>
            public List<string> Problemes = new List<string>();
            /// <summary>Défauts du son lui-même : signalés, jamais « réparés » (on ne recrée pas un son perdu).</summary>
            public List<string> Abimes = new List<string>();
            public bool Reparable;
            public string PourquoiNon;
            /// <summary>Zones du fichier qui contiennent le son (comparées octet pour octet avant/après réparation).</summary>
            public List<(long Debut, long Fin)> Son = new List<(long, long)>();
            public string Texte => string.Join(" ; ", Problemes);
            public string TexteAbimes => string.Join(" ; ", Abimes.Concat(PourquoiNon != null && Problemes.Count > 0 ? new[] { "non réparable : " + PourquoiNon } : new string[0]));
        }

        static readonly Dictionary<string, Func<string, Diag>> Analyseurs = new Dictionary<string, Func<string, Diag>>(StringComparer.OrdinalIgnoreCase)
        {
            { ".flac", DepuisFlac },
            { ".mp3", Mp3Structure.Analyser }, { ".mp2", Mp3Structure.Analyser },
            { ".m4a", Mp4Structure.Analyser }, { ".m4b", Mp4Structure.Analyser }, { ".mp4", Mp4Structure.Analyser }, { ".alac", Mp4Structure.Analyser },
            { ".wma", AsfStructure.Analyser },
            { ".wav", RiffStructure.AnalyserWav },
            { ".aif", RiffStructure.AnalyserAiff }, { ".aiff", RiffStructure.AnalyserAiff }, { ".aifc", RiffStructure.AnalyserAiff },
            { ".ogg", OggStructure.Analyser }, { ".oga", OggStructure.Analyser }, { ".opus", OggStructure.Analyser }, { ".spx", OggStructure.Analyser },
            { ".ape", TagsFinStructure.Analyser }, { ".wv", TagsFinStructure.Analyser }, { ".mpc", TagsFinStructure.Analyser },
            { ".tta", TagsFinStructure.Analyser }, { ".ofr", TagsFinStructure.Analyser }, { ".aac", TagsFinStructure.Analyser },
            { ".dsf", DsdStructure.AnalyserDsf }, { ".dff", DsdStructure.AnalyserDff },
            { ".mka", MkaStructure.Analyser },
        };

        public static bool Gere(string ext) => Analyseurs.ContainsKey(ext ?? "");

        /// <summary>null = format non contrôlé.</summary>
        public static Diag Analyser(string chemin)
        {
            if (!Analyseurs.TryGetValue(Path.GetExtension(chemin), out var a)) return null;
            return a(chemin);
        }

        /// <summary>Écrit la version réparée dans sortie et la vérifie. Exception si rien à faire, non réparable ou vérification ratée
        /// (la sortie est alors effacée).</summary>
        public static void Reparer(string source, string sortie)
        {
            var ext = Path.GetExtension(source).ToLowerInvariant();
            try
            {
                switch (ext)
                {
                    case ".flac": FlacStructure.Reparer(source, sortie); return;
                    case ".mp3": case ".mp2": Mp3Structure.Reparer(source, sortie); break;
                    case ".m4a": case ".m4b": case ".mp4": case ".alac": Mp4Structure.Reparer(source, sortie); break;
                    case ".wma": AsfStructure.Reparer(source, sortie); break;
                    case ".wav": RiffStructure.ReparerWav(source, sortie); break;
                    case ".aif": case ".aiff": case ".aifc": RiffStructure.ReparerAiff(source, sortie); break;
                    case ".ogg": case ".oga": case ".opus": case ".spx": OggStructure.Reparer(source, sortie); break;
                    case ".dsf": DsdStructure.ReparerDsf(source, sortie); break;
                    case ".dff": DsdStructure.ReparerDff(source, sortie); break;
                    case ".mka": MkaStructure.Reparer(source, sortie); break;
                    default: TagsFinStructure.Reparer(source, sortie); break;
                }
                File.SetLastWriteTimeUtc(sortie, File.GetLastWriteTimeUtc(source));
                var v = Analyser(sortie);
                if (v == null || v.Problemes.Count > 0) throw new IOException("Vérification : la structure réécrite n'est pas propre (" + (v?.Texte ?? "illisible") + ")");
                var avant = Analyser(source);
                if (avant.Son.Count == 0 || v.Son.Count == 0) throw new IOException("Vérification : son introuvable");
                VerifierSon(source, avant.Son, sortie, v.Son);
            }
            catch { try { if (File.Exists(sortie)) File.Delete(sortie); } catch { } throw; }
        }

        static Diag DepuisFlac(string chemin)
        {
            var d = FlacStructure.Lire(chemin);
            if (d == null) return new Diag { Abimes = { "ce n'est pas un FLAC (en-tête « fLaC » absent)" } };
            var r = new Diag { Reparable = d.Reparable, PourquoiNon = d.PourquoiNon };
            r.Problemes.AddRange(d.Problemes);
            return r;
        }

        // ---------------- outils communs ----------------

        /// <summary>Lecture à accès direct, tolérante (lit ce qui existe).</summary>
        public sealed class Lecteur : IDisposable
        {
            readonly FileStream fs;
            public readonly long Taille;
            public Lecteur(string chemin) { fs = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16); Taille = fs.Length; }
            public byte[] Lire(long pos, long n)
            {
                if (pos < 0 || pos >= Taille || n <= 0) return new byte[0];
                var r = new byte[(int)Math.Min(n, Taille - pos)];
                fs.Position = pos; int lu = 0;
                while (lu < r.Length) { int k = fs.Read(r, lu, r.Length - lu); if (k <= 0) break; lu += k; }
                if (lu < r.Length) Array.Resize(ref r, lu);
                return r;
            }
            public void Copier(long debut, long fin, Stream o, HashAlgorithm h = null)
            {
                var buf = new byte[1 << 20]; fs.Position = debut; long reste = fin - debut;
                while (reste > 0)
                {
                    int r = fs.Read(buf, 0, (int)Math.Min(buf.Length, reste)); if (r <= 0) throw new IOException("lecture incomplète");
                    o?.Write(buf, 0, r); h?.TransformBlock(buf, 0, r, null, 0); reste -= r;
                }
            }
            public void Dispose() => fs.Dispose();
        }

        /// <summary>SHA-256 de zones d'un fichier mises bout à bout (le son).</summary>
        public static string Empreinte(string chemin, IEnumerable<(long Debut, long Fin)> zones)
        {
            using (var l = new Lecteur(chemin))
            using (var h = SHA256.Create())
            {
                foreach (var (a, b) in zones) l.Copier(a, b, null, h);
                h.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(h.Hash).Replace("-", "");
            }
        }

        public static void VerifierSon(string source, IEnumerable<(long, long)> zonesSource, string sortie, IEnumerable<(long, long)> zonesSortie)
        {
            if (Empreinte(source, zonesSource) != Empreinte(sortie, zonesSortie))
                throw new IOException("Vérification : le son du fichier réécrit n'est pas identique à l'original");
        }

        public static uint U32be(byte[] b, int p) => (uint)(b[p] << 24 | b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3]);
        public static uint U32le(byte[] b, int p) => (uint)(b[p] | b[p + 1] << 8 | b[p + 2] << 16 | b[p + 3] << 24);
        public static ulong U64be(byte[] b, int p) => (ulong)U32be(b, p) << 32 | U32be(b, p + 4);
        public static ulong U64le(byte[] b, int p) => U32le(b, p) | (ulong)U32le(b, p + 4) << 32;
        public static void W32be(byte[] b, int p, uint v) { b[p] = (byte)(v >> 24); b[p + 1] = (byte)(v >> 16); b[p + 2] = (byte)(v >> 8); b[p + 3] = (byte)v; }
        public static void W32le(byte[] b, int p, uint v) { b[p] = (byte)v; b[p + 1] = (byte)(v >> 8); b[p + 2] = (byte)(v >> 16); b[p + 3] = (byte)(v >> 24); }
        public static void W64be(byte[] b, int p, ulong v) { W32be(b, p, (uint)(v >> 32)); W32be(b, p + 4, (uint)v); }
        public static void W64le(byte[] b, int p, ulong v) { W32le(b, p, (uint)v); W32le(b, p + 4, (uint)(v >> 32)); }
        public static bool Ascii(byte[] b, int p, string s) { if (p < 0 || p + s.Length > b.Length) return false; for (int i = 0; i < s.Length; i++) if (b[p + i] != s[i]) return false; return true; }
        public static bool QueDesZeros(byte[] b) => b.All(x => x == 0);

        /// <summary>Vrai si la zone [de ; fin du fichier[ contient autre chose que des zéros et des tags connus (ID3, APE, Lyrics3).
        /// Juste après le son, ces octets peuvent être du son que l'en-tête n'annonce pas : on ne les retire jamais.</summary>
        public static bool ResteInconnu(Lecteur l, long de)
        {
            long fin = LireTagsFin(l, de, new List<TagZone>(), new Diag());
            var h = l.Lire(de, 10);
            if (h.Length == 10 && Ascii(h, 0, "ID3") && ((h[6] | h[7] | h[8] | h[9]) & 0x80) == 0)
            {
                long suite = de + 10 + ((h[6] << 21) | (h[7] << 14) | (h[8] << 7) | h[9]) + ((h[5] & 0x10) != 0 ? 10 : 0);
                if (suite <= fin) de = suite;
            }
            for (long p = de; p < fin; p += 1 << 20) if (!QueDesZeros(l.Lire(p, Math.Min(1 << 20, fin - p)))) return true;
            return false;
        }

        /// <summary>Au-delà, des octets inconnus à côté du son ne sont pas retirés.</summary>
        public const long MaxOctetsInconnus = 64 << 10;

        /// <summary>Des octets qui suivent le son ne sont pas identifiés : fichier signalé, jamais réécrit.</summary>
        public static void SonDouteux(Diag d, long octets)
        {
            d.Abimes.Add($"{octets} octets inconnus à côté du son : peut-être du son que l'en-tête n'annonce pas");
            d.PourquoiNon = d.PourquoiNon ?? "une réparation pourrait couper du son";
        }

        // ---------------- tags ID3v2 / APE / ID3v1 placés avant ou après le son ----------------

        public class TagZone { public long Debut, Fin; public string Sorte; public byte[] Octets; }

        /// <summary>Tags ID3v2 en tête de fichier (empilés compris). Renvoie la position après le dernier.</summary>
        public static long LireId3Tete(Lecteur l, List<TagZone> tags, Diag d)
        {
            long p = 0;
            while (true)
            {
                var h = l.Lire(p, 10);
                if (h.Length < 10 || !Ascii(h, 0, "ID3") || h[3] < 2 || h[3] > 4 || h[3] == 0xFF) break;
                if (((h[6] | h[7] | h[8] | h[9]) & 0x80) != 0) { d.Abimes.Add("tag ID3 à la taille illisible"); d.PourquoiNon = "tag ID3 illisible"; break; }
                long n = (h[6] << 21) | (h[7] << 14) | (h[8] << 7) | h[9];
                long fin = p + 10 + n + ((h[5] & 0x10) != 0 ? 10 : 0);
                if (fin > l.Taille) { d.Abimes.Add("tag ID3 plus long que le fichier"); d.PourquoiNon = "tag ID3 tronqué"; break; }
                tags.Add(new TagZone { Debut = p, Fin = fin, Sorte = "ID3v2", Octets = l.Lire(p, fin - p) });
                p = fin;
                // octets nuls entre deux tags (remplissage hors tag) : on les passe
                var z = l.Lire(p, 4096); int k = 0; while (k < z.Length && z[k] == 0) k++;
                if (k < z.Length && k > 0 && Ascii(z, k, "ID3")) p += k;
            }
            if (tags.Count > 1) d.Problemes.Add($"{tags.Count} tags ID3 empilés au début (les logiciels n'en lisent qu'un)");
            return p;
        }

        /// <summary>Tags de fin (ID3v1, APEv2, Lyrics3) lus depuis la fin. Renvoie la position du début de ces tags.</summary>
        public static long LireTagsFin(Lecteur l, long debutMin, List<TagZone> tags, Diag d)
        {
            long fin = l.Taille;
            for (int garde = 0; garde < 16; garde++)
            {
                if (fin - 128 >= debutMin && Ascii(l.Lire(fin - 128, 3), 0, "TAG")) { tags.Insert(0, new TagZone { Debut = fin - 128, Fin = fin, Sorte = "ID3v1" }); fin -= 128; continue; }
                if (fin - 32 >= debutMin)
                {
                    var f = l.Lire(fin - 32, 32);
                    if (Ascii(f, 0, "APETAGEX"))
                    {
                        long taille = U32le(f, 12); bool entete = (f[23] & 0x80) != 0;
                        long debut = fin - taille - (entete ? 32 : 0);
                        if (taille >= 32 && debut >= debutMin) { tags.Insert(0, new TagZone { Debut = debut, Fin = fin, Sorte = "APE" }); fin = debut; continue; }
                    }
                }
                if (fin - 15 >= debutMin)
                {
                    var f = l.Lire(fin - 15, 15);
                    if (Ascii(f, 6, "LYRICS200") && long.TryParse(System.Text.Encoding.ASCII.GetString(f, 0, 6), out long n))
                    {
                        long debut = fin - 15 - n;
                        if (debut >= debutMin && Ascii(l.Lire(debut, 11), 0, "LYRICSBEGIN")) { tags.Insert(0, new TagZone { Debut = debut, Fin = fin, Sorte = "Lyrics3" }); fin = debut; continue; }
                    }
                }
                if (fin - 10 >= debutMin)
                {
                    var f = l.Lire(fin - 10, 10);
                    if (Ascii(f, 0, "3DI"))
                    {
                        long n = (f[6] << 21) | (f[7] << 14) | (f[8] << 7) | f[9];
                        long debut = fin - 20 - n;
                        if (debut >= debutMin && Ascii(l.Lire(debut, 3), 0, "ID3")) { tags.Insert(0, new TagZone { Debut = debut, Fin = fin, Sorte = "ID3v2 fin" }); fin = debut; continue; }
                    }
                }
                break;
            }
            foreach (var g in tags.GroupBy(t => t.Sorte).Where(g => g.Count() > 1))
                d.Problemes.Add($"{g.Count()} tags {g.Key} empilés à la fin");
            foreach (var t in tags) if (t.Octets == null) t.Octets = l.Lire(t.Debut, t.Fin - t.Debut);
            return fin;
        }

        /// <summary>Un seul tag de chaque sorte : celui que les logiciels lisent (le plus proche de la fin), dans l'ordre d'origine.</summary>
        public static List<TagZone> TagsFinGardes(List<TagZone> fin)
        {
            var vus = new HashSet<string>(); var l = new List<TagZone>();
            for (int i = fin.Count - 1; i >= 0; i--) if (vus.Add(fin[i].Sorte)) l.Insert(0, fin[i]);
            return l;
        }

        /// <summary>Champs d'un tag ID3 retiré (placé là où le format n'en veut pas) recopiés dans le tag propre du fichier réparé,
        /// seulement ceux qui y manquent.</summary>
        public static void ReporterChamps(List<TagZone> id3, string sortie)
        {
            if (id3 == null || id3.Count == 0) return;
            TagLib.Id3v2.Tag src;
            try { src = new TagLib.Id3v2.Tag(new TagLib.ByteVector(FusionId3(id3))); } catch { return; }
            using (var f = TagLib.File.Create(sortie))
            {
                var t = f.Tag; bool change = false;
                void S(Func<bool> vide, Action a) { if (vide()) { a(); change = true; } }
                if (!string.IsNullOrEmpty(src.Title)) S(() => string.IsNullOrEmpty(t.Title), () => t.Title = src.Title);
                if (src.Performers.Length > 0) S(() => t.Performers.Length == 0, () => t.Performers = src.Performers);
                if (src.AlbumArtists.Length > 0) S(() => t.AlbumArtists.Length == 0, () => t.AlbumArtists = src.AlbumArtists);
                if (!string.IsNullOrEmpty(src.Album)) S(() => string.IsNullOrEmpty(t.Album), () => t.Album = src.Album);
                if (src.Composers.Length > 0) S(() => t.Composers.Length == 0, () => t.Composers = src.Composers);
                if (src.Genres.Length > 0) S(() => t.Genres.Length == 0, () => t.Genres = src.Genres);
                if (src.Year > 0) S(() => t.Year == 0, () => t.Year = src.Year);
                if (src.Track > 0) S(() => t.Track == 0, () => t.Track = src.Track);
                if (src.Disc > 0) S(() => t.Disc == 0, () => t.Disc = src.Disc);
                if (!string.IsNullOrEmpty(src.Comment)) S(() => string.IsNullOrEmpty(t.Comment), () => t.Comment = src.Comment);
                if (!string.IsNullOrEmpty(src.Lyrics)) S(() => string.IsNullOrEmpty(t.Lyrics), () => t.Lyrics = src.Lyrics);
                if (src.Pictures.Length > 0) S(() => t.Pictures.Length == 0, () => t.Pictures = src.Pictures);
                if (change) f.Save();
            }
        }

        /// <summary>Tags ID3v2 empilés réunis en un seul : le premier (celui que lisent les logiciels), complété par les champs
        /// qui n'existent que dans les autres. Un seul tag : recopié tel quel.</summary>
        public static byte[] FusionId3(List<TagZone> tags)
        {
            if (tags.Count == 0) return new byte[0];
            if (tags.Count == 1) return tags[0].Octets;
            var t = new TagLib.Id3v2.Tag(new TagLib.ByteVector(tags[0].Octets));
            string Cle(TagLib.Id3v2.Frame f)
            {
                var id = f.FrameId.ToString();
                if (f is TagLib.Id3v2.UserTextInformationFrame u) return id + "|" + u.Description;
                if (f is TagLib.Id3v2.CommentsFrame c) return id + "|" + c.Description + "|" + c.Language;
                if (f is TagLib.Id3v2.UnsynchronisedLyricsFrame ly) return id + "|" + ly.Description + "|" + ly.Language;
                if (f is TagLib.Id3v2.AttachmentFrame a) return id + "|" + a.Type + "|" + a.Description;
                if (f is TagLib.Id3v2.PrivateFrame pr) return id + "|" + pr.Owner;
                if (f is TagLib.Id3v2.UserUrlLinkFrame uu) return id + "|" + uu.Description;
                return id;
            }
            var presents = new HashSet<string>(t.GetFrames().Select(Cle));
            foreach (var autre in tags.Skip(1))
            {
                TagLib.Id3v2.Tag a;
                try { a = new TagLib.Id3v2.Tag(new TagLib.ByteVector(autre.Octets)); } catch { continue; }
                foreach (var f in a.GetFrames().ToList())
                    if (presents.Add(Cle(f))) t.AddFrame(f.Clone());
            }
            return t.Render().Data;
        }
    }
}
