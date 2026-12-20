using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace RangeurMusique
{
    /// <summary>
    /// Fichiers WAV : lecture tolérante des deux zones de tags (RIFF INFO et ID3), y compris quand un logiciel
    /// les a mal placées (bloc décalé d'un octet, ancien ID3 caché dans un bloc « JUNK »), réécriture propre
    /// (le son est recopié tel quel et vérifié par SHA-256) et conversion en FLAC (encodeur officiel, MD5 du son vérifié).
    /// </summary>
    public static class Wav
    {
        public class Bloc { public string Id; public long Pos; public long Taille; public long Contenu => Pos + 8; }

        public class Valeurs
        {
            public string Titre, Artiste, ArtisteAlbum, Album, Genre, Annee;
            public int Piste;
            public bool Vide => Titre == null && Artiste == null && ArtisteAlbum == null && Album == null && Genre == null && Annee == null && Piste == 0;
            public IEnumerable<string> Champs()
            {
                if (Titre != null) yield return "titre"; if (Artiste != null) yield return "artiste"; if (ArtisteAlbum != null) yield return "artiste de l'album";
                if (Album != null) yield return "album"; if (Piste > 0) yield return "n° de piste"; if (Annee != null) yield return "année"; if (Genre != null) yield return "genre";
            }
        }

        public class Lecture
        {
            public long Longueur;
            public List<Bloc> Blocs = new List<Bloc>();
            public Bloc Fmt, Data;
            public bool Decale;          // un bloc mal placé (octet de bourrage manquant, déchet entre deux blocs)
            public bool FinIllisible;    // des octets en fin de fichier n'ont pas pu être lus comme des blocs
            public bool TailleRiffFausse;
            public bool SonDouteux;      // octets inconnus juste après le son (taille du son annoncée trop petite ?) : fichier jamais réécrit ni converti
            public List<Bloc> Sons = new List<Bloc>(); // tous les blocs de son
            public List<KeyValuePair<string, byte[]>> InfoBrut = new List<KeyValuePair<string, byte[]>>();
            public byte[] Id3, Id3Junk;      // dernier bloc ID3 / dernier ID3 caché dans un « JUNK »
            public List<byte[]> Id3Liste = new List<byte[]>(), JunkListe = new List<byte[]>(); // dans l'ordre du fichier (le dernier = le plus récent)
            public Valeurs Id3Premier = new Valeurs(); // ce que voient la plupart des lecteurs (premier bloc)
            public Valeurs Info = new Valeurs(), Id3v = new Valeurs(), Junk = new Valeurs(), Fusion = new Valeurs();
            public int Canaux, Bits, Frequence, Format, BlockAlign;
            public bool Propre => !Decale && !FinIllisible && !TailleRiffFausse;
            public bool Pcm => (Format == 1 || Format == 0xFFFE) && (Bits == 16 || Bits == 24) && BlockAlign == Canaux * Bits / 8 && Canaux >= 1 && Canaux <= 8;
        }

        static readonly HashSet<string> Connus = new HashSet<string> { "fmt ", "data", "LIST", "id3 ", "ID3 ", "JUNK", "junk", "PAD ", "FLLR", "bext", "iXML", "_PMX", "SMED", "acid", "bmpi", "bmpm",
            "fact", "cue ", "smpl", "inst", "DISP", "plst", "cart", "umid", "minf", "elm1", "regn", "ResU", "afsp", "PEAK", "levl", "axml", "LGWV", "MD5 ", "wavl", "slnt", "chna", "axml", "SyLp", "Fake" };
        static bool EstJunk(string id) => id == "JUNK" || id == "junk" || id == "PAD " || id == "FLLR";
        static bool Imprimable(byte[] b, int o) { for (int i = 0; i < 4; i++) if (b[o + i] < 32 || b[o + i] > 126) return false; return true; }
        // identifiant de champ INFO : toujours « I » ou « i » suivi de 3 lettres/chiffres (IART, INAM, iaar…) ; le reste = morceau de texte décalé
        static bool IdInfo(byte[] b, int o)
        {
            if (b[o] != 'I' && b[o] != 'i') return false;
            for (int i = 1; i < 4; i++) { var ch = (char)b[o + i]; if (!(ch >= 'A' && ch <= 'Z' || ch >= 'a' && ch <= 'z' || ch >= '0' && ch <= '9')) return false; }
            return BitConverter.ToUInt32(b, o + 4) <= (uint)(b.Length - o - 8) + 1;
        }

        public static Lecture Lire(string chemin)
        {
            var l = new Lecture();
            using (var fs = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                l.Longueur = fs.Length;
                var h = new byte[12];
                if (fs.Read(h, 0, 12) < 12 || Encoding.ASCII.GetString(h, 0, 4) != "RIFF" || Encoding.ASCII.GetString(h, 8, 4) != "WAVE") return null;
                l.TailleRiffFausse = BitConverter.ToUInt32(h, 4) + 8L != fs.Length;
                long pos = 12;
                var e = new byte[8];
                string IdA(long p) { if (p < 12 || p + 8 > fs.Length) return null; fs.Position = p; fs.Read(e, 0, 8); return Imprimable(e, 0) ? Encoding.ASCII.GetString(e, 0, 4) : null; }
                long TailleA(long p) { fs.Position = p + 4; var t = new byte[4]; fs.Read(t, 0, 4); return BitConverter.ToUInt32(t, 0); }
                bool Plausible(long p) { var id = IdA(p); return id != null && Connus.Contains(id) && p + 8 + TailleA(p) <= fs.Length + 1; }
                while (pos + 8 <= fs.Length)
                {
                    if (!Plausible(pos))
                    {
                        // resynchronisation : bloc suivant cherché dans les 1 024 octets qui suivent
                        long trouve = -1;
                        for (long p = pos + 1; p <= Math.Min(pos + 1024, fs.Length - 8); p++) if (Plausible(p)) { trouve = p; break; }
                        if (l.Blocs.LastOrDefault()?.Id == "data")
                        {
                            // un octet décalé se rattrape ; davantage peut être du son
                            if (trouve - pos > 1 && !Structure.QueDesZeros(Octets(fs, pos, (int)(trouve - pos)))) l.SonDouteux = true;
                        }
                        if (trouve < 0) { l.FinIllisible = true; break; }
                        l.Decale = true; pos = trouve;
                    }
                    var id = IdA(pos); var taille = TailleA(pos);
                    var b = new Bloc { Id = id, Pos = pos, Taille = Math.Min(taille, fs.Length - pos - 8) };
                    l.Blocs.Add(b);
                    long suivant = pos + 8 + taille;
                    if ((taille & 1) == 1)
                    {
                        if (suivant + 1 + 8 <= fs.Length && Plausible(suivant + 1)) suivant += 1;
                        else if (Plausible(suivant)) l.Decale = true;      // octet de bourrage manquant
                        else suivant += 1;
                    }
                    pos = suivant;
                }
                if (pos < fs.Length - 1)
                {
                    l.FinIllisible = true;
                    if (l.Blocs.LastOrDefault()?.Id == "data") using (var lt = new Structure.Lecteur(chemin)) l.SonDouteux |= Structure.ResteInconnu(lt, pos);
                }
                l.Fmt = l.Blocs.FirstOrDefault(x => x.Id == "fmt ");
                l.Data = l.Blocs.FirstOrDefault(x => x.Id == "data");
                l.Sons = l.Blocs.Where(x => x.Id == "data").ToList();
                if (l.Fmt != null && l.Fmt.Taille >= 16)
                {
                    var f = Octets(fs, l.Fmt.Contenu, 16);
                    l.Format = BitConverter.ToUInt16(f, 0); l.Canaux = BitConverter.ToUInt16(f, 2); l.Frequence = (int)BitConverter.ToUInt32(f, 4);
                    l.BlockAlign = BitConverter.ToUInt16(f, 12); l.Bits = BitConverter.ToUInt16(f, 14);
                }
                foreach (var b in l.Blocs)
                {
                    if (b.Id == "LIST" && b.Taille >= 4 && Encoding.ASCII.GetString(Octets(fs, b.Contenu, 4)) == "INFO")
                    {
                        var c = Octets(fs, b.Contenu + 4, (int)Math.Min(b.Taille - 4, 1 << 20));
                        int q = 0;
                        while (q + 8 <= c.Length)
                        {
                            if (!IdInfo(c, q)) { q++; continue; } // sous-bloc décalé : on avance
                            var sid = Encoding.ASCII.GetString(c, q, 4); int st = (int)Math.Min(BitConverter.ToUInt32(c, q + 4), (uint)(c.Length - q - 8));
                            var v = new byte[st]; Array.Copy(c, q + 8, v, 0, st);
                            l.InfoBrut.RemoveAll(k => k.Key == sid); l.InfoBrut.Add(new KeyValuePair<string, byte[]>(sid, v)); // bloc INFO le plus récent
                            q += 8 + st;
                            if ((st & 1) == 1 && q < c.Length && c[q] == 0) q++;
                        }
                    }
                    else if ((b.Id == "id3 " || b.Id == "ID3 ") && b.Taille >= 10)
                    {
                        var c = Octets(fs, b.Contenu, (int)Math.Min(b.Taille, 64L << 20));
                        if (c[0] == 'I' && c[1] == 'D' && c[2] == '3') { l.Id3 = c; l.Id3Liste.Add(c); }
                    }
                    else if (EstJunk(b.Id) && b.Taille >= 10)
                    {
                        var deb = Octets(fs, b.Contenu, 3);
                        if (deb[0] == 'I' && deb[1] == 'D' && deb[2] == '3')
                        {
                            var c = Octets(fs, b.Contenu, (int)Math.Min(b.Taille, 64L << 20));
                            l.Id3Junk = c; l.JunkListe.Add(c);
                        }
                    }
                }
            }
            foreach (var kv in l?.InfoBrut ?? new List<KeyValuePair<string, byte[]>>())
            {
                var t = Texte(kv.Value);
                if (t == null) continue;
                switch (kv.Key)
                {
                    case "INAM": l.Info.Titre = t; break;
                    case "IART": l.Info.Artiste = t; break;
                    case "IPRD": l.Info.Album = t; break;
                    case "iaar": case "IAAR": l.Info.ArtisteAlbum = t; break;
                    case "IGNR": l.Info.Genre = t; break;
                    case "ICRD": if (t.Length >= 4 && int.TryParse(t.Substring(0, 4), out _)) l.Info.Annee = t.Substring(0, 4); break;
                    case "ITRK": case "IPRT": case "itrk": if (l.Info.Piste == 0 && int.TryParse(new string(t.TakeWhile(char.IsDigit).ToArray()), out var n) && n > 0 && n < 1000) l.Info.Piste = n; break;
                }
            }
            // pour chaque champ : la valeur la plus récente (dernier bloc ID3 qui l'a), puis INFO, puis les anciens ID3 cachés dans « JUNK »
            l.Id3v = Fusionner(Enumerable.Reverse(l.Id3Liste).Select(DepuisId3).ToArray());
            l.Id3Premier = DepuisId3(l.Id3Liste.FirstOrDefault());
            l.Junk = Fusionner(Enumerable.Reverse(l.JunkListe).Select(DepuisId3).ToArray());
            l.Fusion = Fusionner(l.Id3v, l.Info, l.Junk);
            return l;
        }

        static byte[] Octets(Stream fs, long pos, int n)
        {
            var b = new byte[Math.Max(0, n)]; fs.Position = pos; int lu = 0;
            while (lu < b.Length) { int r = fs.Read(b, lu, b.Length - lu); if (r <= 0) break; lu += r; }
            if (lu < b.Length) Array.Resize(ref b, lu);
            return b;
        }

        static readonly Encoding Win1252 = Encoding.GetEncoding(1252);
        static readonly Encoding Utf8Strict = new UTF8Encoding(false, true);
        static string Texte(byte[] v)
        {
            int n = v.Length; while (n > 0 && (v[n - 1] == 0 || v[n - 1] == ' ')) n--;
            if (n == 0) return null;
            string s;
            try { s = Utf8Strict.GetString(v, 0, n); } catch { s = Win1252.GetString(v, 0, n); }
            s = s.Replace("\0", "").Trim();
            return s.Length == 0 ? null : s;
        }

        static Valeurs DepuisId3(byte[] b)
        {
            var v = new Valeurs();
            if (b == null) return v;
            try
            {
                var t = new TagLib.Id3v2.Tag(new TagLib.ByteVector(b));
                string P(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
                v.Titre = P(t.Title); v.Artiste = P(string.Join("/", t.Performers ?? new string[0])); v.ArtisteAlbum = P(string.Join("/", t.AlbumArtists ?? new string[0]));
                v.Album = P(t.Album); v.Genre = P(string.Join("/", t.Genres ?? new string[0])); v.Annee = t.Year > 0 ? t.Year.ToString() : null; v.Piste = (int)Math.Min(t.Track, 999);
            }
            catch { }
            return v;
        }

        public static Valeurs Fusionner(params Valeurs[] l)
        {
            var r = new Valeurs();
            foreach (var v in l)
            {
                r.Titre = r.Titre ?? v.Titre; r.Artiste = r.Artiste ?? v.Artiste; r.ArtisteAlbum = r.ArtisteAlbum ?? v.ArtisteAlbum; r.Album = r.Album ?? v.Album;
                r.Genre = r.Genre ?? v.Genre; r.Annee = r.Annee ?? v.Annee; if (r.Piste == 0) r.Piste = v.Piste;
            }
            return r;
        }

        /// <summary>Champs de la zone qui manquent ou diffèrent de la valeur retenue.</summary>
        static IEnumerable<string> Differences(Valeurs z, Valeurs f, bool info)
        {
            string D(string nom, string a, string b) => b == null || a == b ? null : a == null ? nom + " ajouté" : $"{nom} « {a} » → « {b} »";
            foreach (var x in new[] { D("titre", z.Titre, f.Titre), D("artiste", z.Artiste, f.Artiste), info ? null : D("artiste de l'album", z.ArtisteAlbum, f.ArtisteAlbum),
                D("album", z.Album, f.Album), D("n° de piste", z.Piste > 0 ? z.Piste.ToString() : null, f.Piste > 0 ? f.Piste.ToString() : null), D("année", z.Annee, f.Annee), D("genre", z.Genre, f.Genre) })
                if (x != null) yield return x;
        }

        static IEnumerable<string> Manquants(Valeurs zone, Valeurs fusion, bool info)
        {
            if (fusion.Titre != null && zone.Titre == null) yield return "titre";
            if (fusion.Artiste != null && zone.Artiste == null) yield return "artiste";
            if (!info && fusion.ArtisteAlbum != null && zone.ArtisteAlbum == null) yield return "artiste de l'album";
            if (fusion.Album != null && zone.Album == null) yield return "album";
            if (fusion.Piste > 0 && zone.Piste == 0) yield return "n° de piste";
            if (fusion.Annee != null && zone.Annee == null) yield return "année";
            if (fusion.Genre != null && zone.Genre == null) yield return "genre";
        }

        /// <summary>Ce qu'une réparation apporterait (null = rien à faire).</summary>
        public static string ARparer(Lecture l)
        {
            if (l == null || l.Fmt == null || l.Data == null || l.SonDouteux || l.Fusion.Vide) return null;
            var mi = Differences(l.Info, l.Fusion, true).ToList(); var m3 = Differences(l.Id3Premier, l.Fusion, false).ToList();
            var r = new List<string>();
            if (!l.Propre) r.Add("blocs mal placés remis en ordre");
            if (l.Id3Liste.Count > 1) r.Add($"{l.Id3Liste.Count} versions successives des tags ID3 réunies en une (valeur la plus récente de chaque champ)");
            if (l.Id3Liste.Count == 0 && l.JunkListe.Count > 0) r.Add("tags ID3 cachés dans un bloc « JUNK » remis en place");
            if (mi.Count > 0) r.Add("zone INFO : " + string.Join(", ", mi));
            if (m3.Count > 0) r.Add("zone ID3 : " + string.Join(", ", m3));
            return r.Count == 0 ? null : string.Join(" ; ", r);
        }

        // ---------------- Réécriture propre ----------------

        static byte[] SousBloc(string id, byte[] v)
        {
            var ms = new MemoryStream();
            ms.Write(Encoding.ASCII.GetBytes(id), 0, 4); ms.Write(BitConverter.GetBytes((uint)v.Length), 0, 4); ms.Write(v, 0, v.Length);
            if ((v.Length & 1) == 1) ms.WriteByte(0);
            return ms.ToArray();
        }
        static byte[] TexteInfo(string s)
        {
            var b = Win1252.GetBytes(s);
            if (Win1252.GetString(b) != s) b = Encoding.UTF8.GetBytes(s); // caractères hors Windows-1252 (cyrillique…) : UTF-8
            var r = new byte[b.Length + 1]; Array.Copy(b, r, b.Length); return r;
        }

        static byte[] NouvelleInfo(Lecture l)
        {
            var f = l.Fusion;
            var liste = l.InfoBrut.Select(kv => new KeyValuePair<string, byte[]>(kv.Key, kv.Value)).ToList();
            void Mettre(string id, string val, params string[] autres)
            {
                if (val == null) return;
                int i = liste.FindIndex(k => k.Key == id);
                liste.RemoveAll(k => autres.Contains(k.Key));
                i = liste.FindIndex(k => k.Key == id);
                var kv = new KeyValuePair<string, byte[]>(id, TexteInfo(val));
                if (i >= 0) liste[i] = kv; else liste.Add(kv);
            }
            // mêmes valeurs que la zone ID3 (les plus récentes) ; les autres champs INFO (commentaire, logiciel…) sont gardés
            Mettre("INAM", f.Titre); Mettre("IART", f.Artiste); Mettre("IPRD", f.Album); Mettre("iaar", f.ArtisteAlbum, "IAAR");
            Mettre("ITRK", f.Piste > 0 ? f.Piste.ToString() : null, "IPRT", "itrk"); Mettre("IGNR", f.Genre);
            if (f.Annee != null && !(liste.FirstOrDefault(k => k.Key == "ICRD").Value is byte[] d && (Texte(d) ?? "").StartsWith(f.Annee))) Mettre("ICRD", f.Annee);
            var ms = new MemoryStream();
            ms.Write(Encoding.ASCII.GetBytes("INFO"), 0, 4);
            foreach (var kv in liste) { var sb = SousBloc(kv.Key, kv.Value); ms.Write(sb, 0, sb.Length); }
            return ms.ToArray();
        }

        static byte[] NouvelID3(Lecture l)
        {
            var f = l.Fusion;
            var base3 = l.Id3 ?? l.Id3Junk;
            TagLib.Id3v2.Tag t;
            try { t = base3 != null ? new TagLib.Id3v2.Tag(new TagLib.ByteVector(base3)) : new TagLib.Id3v2.Tag(); } catch { t = new TagLib.Id3v2.Tag(); }
            if (base3 == null) t.Version = 3;
            if (f.Titre != null && t.Title != f.Titre) t.Title = f.Titre;
            if (f.Artiste != null && string.Join("/", t.Performers ?? new string[0]) != f.Artiste) t.Performers = new[] { f.Artiste };
            if (f.ArtisteAlbum != null && string.Join("/", t.AlbumArtists ?? new string[0]) != f.ArtisteAlbum) t.AlbumArtists = new[] { f.ArtisteAlbum };
            if (f.Album != null && t.Album != f.Album) t.Album = f.Album;
            if (f.Piste > 0 && t.Track != f.Piste) t.Track = (uint)f.Piste;
            if (f.Annee != null && uint.TryParse(f.Annee, out var y) && t.Year != y) t.Year = y;
            if (f.Genre != null && string.Join("/", t.Genres ?? new string[0]) != f.Genre) t.Genres = new[] { f.Genre };
            if (t.Pictures == null || t.Pictures.Length == 0)
            {
                // pochette : la plus récente des anciennes versions
                foreach (var b in Enumerable.Reverse(l.Id3Liste).Concat(Enumerable.Reverse(l.JunkListe)))
                {
                    try { var p = new TagLib.Id3v2.Tag(new TagLib.ByteVector(b)).Pictures; if (p != null && p.Length > 0) { t.Pictures = p; break; } } catch { }
                }
            }
            return t.Render().Data;
        }

        public static string Sha256(Stream s, long pos, long n)
        {
            using (var sha = SHA256.Create())
            {
                s.Position = pos; var buf = new byte[1 << 20]; long reste = n;
                while (reste > 0) { int r = s.Read(buf, 0, (int)Math.Min(buf.Length, reste)); if (r <= 0) break; sha.TransformBlock(buf, 0, r, null, 0); reste -= r; }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }

        const string MessageSonDouteux = "des octets inconnus suivent le son : la taille annoncée est peut-être fausse, du son pourrait être coupé";

        /// <summary>Écrit dans « sortie » une copie propre du WAV : mêmes blocs (son recopié octet par octet), sans les blocs « JUNK »,
        /// avec une zone INFO et une zone ID3 complètes et bien placées. Vérifie le résultat ; exception si quoi que ce soit diffère.</summary>
        public static void Reecrire(string source, string sortie, Valeurs imposees = null, Valeurs repli = null)
        {
            var l = Lire(source);
            if (l?.Fmt == null || l.Data == null) throw new IOException("WAV illisible");
            if (l.SonDouteux) throw new IOException(MessageSonDouteux);
            l.Fusion = Fusionner(imposees ?? new Valeurs(), l.Fusion, repli ?? new Valeurs());
            var info = NouvelleInfo(l); var id3 = NouvelID3(l);
            string shaData, shaFmt;
            using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                shaData = string.Join("|", l.Sons.Select(b => Sha256(src, b.Contenu, b.Taille))); shaFmt = Sha256(src, l.Fmt.Contenu, l.Fmt.Taille);
                using (var o = new FileStream(sortie, FileMode.CreateNew, FileAccess.Write))
                {
                    o.Write(Encoding.ASCII.GetBytes("RIFF"), 0, 4); o.Write(new byte[4], 0, 4); o.Write(Encoding.ASCII.GetBytes("WAVE"), 0, 4);
                    bool infoEcrite = false;
                    void Ecrire(string id, byte[] contenu) { var b = SousBloc(id, contenu); o.Write(b, 0, b.Length); }
                    foreach (var b in l.Blocs)
                    {
                        if (EstJunk(b.Id) || b.Id == "id3 " || b.Id == "ID3 ") continue;
                        if (b.Id == "LIST" && Encoding.ASCII.GetString(Octets(src, b.Contenu, 4)) == "INFO") { if (!infoEcrite) { Ecrire("LIST", info); infoEcrite = true; } continue; }
                        o.Write(Encoding.ASCII.GetBytes(b.Id), 0, 4); o.Write(BitConverter.GetBytes((uint)b.Taille), 0, 4);
                        src.Position = b.Contenu; var buf = new byte[1 << 20]; long reste = b.Taille;
                        while (reste > 0) { int r = src.Read(buf, 0, (int)Math.Min(buf.Length, reste)); if (r <= 0) throw new IOException("lecture incomplète"); o.Write(buf, 0, r); reste -= r; }
                        if ((b.Taille & 1) == 1) o.WriteByte(0);
                    }
                    if (!infoEcrite) Ecrire("LIST", info);
                    Ecrire("id3 ", id3);
                    o.Position = 4; o.Write(BitConverter.GetBytes((uint)(o.Length - 8)), 0, 4);
                }
            }
            File.SetLastWriteTimeUtc(sortie, File.GetLastWriteTimeUtc(source));
            // vérification indépendante : relecture du fichier écrit
            var v = Lire(sortie);
            using (var s = new FileStream(sortie, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (v == null || !v.Propre || v.Data == null || v.Fmt == null || v.SonDouteux
                    || string.Join("|", v.Sons.Select(b => Sha256(s, b.Contenu, b.Taille))) != shaData || Sha256(s, v.Fmt.Contenu, v.Fmt.Taille) != shaFmt)
                    throw new IOException("Vérification : le son réécrit diffère de l'original");
            }
            if (Differences(v.Info, l.Fusion, true).Any() || Differences(v.Id3Premier, l.Fusion, false).Any() || v.Id3Liste.Count != 1)
                throw new IOException("Vérification : les tags relus ne sont pas ceux attendus");
        }

        // ---------------- Conversion en FLAC ----------------

        /// <summary>Encodeur : flac.exe officiel (xiph.org) embarqué, ou celui de la variable RANGEUR_FLAC (tests).</summary>
        public static string Encodeur()
        {
            var env = Environment.GetEnvironmentVariable("RANGEUR_FLAC");
            if (!string.IsNullOrEmpty(env)) return env;
            var arch = Environment.Is64BitOperatingSystem ? "Win64" : "Win32";
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RangeurMusique", "flac-1.5.0-" + arch);
            Directory.CreateDirectory(dir);
            foreach (var n in new[] { "flac.exe", "libFLAC.dll" })
            {
                var dst = Path.Combine(dir, n);
                using (var r = typeof(Wav).Assembly.GetManifestResourceStream("flac." + arch + "." + n))
                {
                    if (r == null) throw new IOException("Encodeur FLAC absent du logiciel");
                    var octets = new byte[r.Length]; int lu = 0; while (lu < octets.Length) { int k = r.Read(octets, lu, octets.Length - lu); if (k <= 0) break; lu += k; }
                    if (File.Exists(dst)) { using (var h = SHA256.Create()) if (h.ComputeHash(File.ReadAllBytes(dst)).SequenceEqual(h.ComputeHash(octets))) continue; }
                    File.WriteAllBytes(dst, octets); continue;
                }
            }
            return Path.Combine(dir, "flac.exe");
        }

        static string Arg(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

        /// <summary>Convertit le son du WAV en FLAC (niveau 8, --verify), tags = fusion des deux zones (+ repli donné).
        /// Contrôle final : la somme MD5 du son stockée dans le FLAC = MD5 calculée ici sur le son du WAV.</summary>
        public static void VersFlac(string source, string sortie, Valeurs imposees = null, Valeurs repli = null)
        {
            var l = Lire(source);
            if (l?.Data == null || !l.Pcm) throw new IOException("WAV non PCM 16/24 bits : non converti");
            if (l.SonDouteux) throw new IOException(MessageSonDouteux);
            if (l.Sons.Count > 1) throw new IOException("le son est en plusieurs blocs : non converti, le FLAC n'en prendrait qu'un");
            var f = Fusionner(imposees ?? new Valeurs(), l.Fusion, repli ?? new Valeurs());
            string md5;
            using (var s = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var m = MD5.Create())
            {
                s.Position = l.Data.Contenu; var buf = new byte[1 << 20]; long reste = l.Data.Taille - l.Data.Taille % l.BlockAlign;
                while (reste > 0) { int r = s.Read(buf, 0, (int)Math.Min(buf.Length, reste)); if (r <= 0) break; m.TransformBlock(buf, 0, r, null, 0); reste -= r; }
                m.TransformFinalBlock(new byte[0], 0, 0); md5 = BitConverter.ToString(m.Hash).Replace("-", "").ToLowerInvariant();
            }
            var a = new StringBuilder("-8 --verify --silent --no-padding --force-raw-format --endian=little --sign=signed");
            a.Append($" --channels={l.Canaux} --bps={l.Bits} --sample-rate={l.Frequence}");
            a.Append(" -o " + Arg(sortie) + " -");
            var psi = new ProcessStartInfo(Encodeur(), a.ToString()) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true, CreateNoWindow = true };
            string err;
            using (var p = Process.Start(psi))
            {
                var errTask = p.StandardError.ReadToEndAsync();
                using (var s = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    s.Position = l.Data.Contenu; var buf = new byte[1 << 20]; long reste = l.Data.Taille - l.Data.Taille % l.BlockAlign;
                    var stdin = p.StandardInput.BaseStream;
                    while (reste > 0) { int r = s.Read(buf, 0, (int)Math.Min(buf.Length, reste)); if (r <= 0) break; stdin.Write(buf, 0, r); reste -= r; }
                    stdin.Close();
                }
                p.WaitForExit();
                err = errTask.Result;
                if (p.ExitCode != 0) { try { if (File.Exists(sortie)) File.Delete(sortie); } catch { } throw new IOException("flac a échoué : " + err.Trim()); }
            }
            // contrôle : MD5 du son dans STREAMINFO
            var md5Flac = Md5Flac(sortie);
            if (md5Flac != md5) { try { File.Delete(sortie); } catch { } throw new IOException("Vérification : le son du FLAC diffère du WAV"); }
            // tags : tous les champs des deux zones (fusion + repli), pochettes comprises, écrits par TagLib dans le FLAC
            try
            {
                l.Fusion = f;
                var t = new TagLib.Id3v2.Tag(new TagLib.ByteVector(NouvelID3(l)));
                var champs = ChampsFlac(t, l);
                using (var ff = TagLib.File.Create(sortie, "audio/x-flac", TagLib.ReadStyle.None))
                {
                    var xc = (TagLib.Ogg.XiphComment)ff.GetTag(TagLib.TagTypes.Xiph, true);
                    foreach (var g in champs.GroupBy(k => k.Key, StringComparer.OrdinalIgnoreCase)) xc.SetField(g.Key, g.Select(k => k.Value).ToArray());
                    ff.Tag.Pictures = t.Pictures ?? new TagLib.IPicture[0];
                    ff.Save();
                }
            }
            catch (Exception e) { try { File.Delete(sortie); } catch { } throw new IOException("Écriture des tags dans le FLAC : " + e.Message); }
            // contrôle final : décodage complet du FLAC tagué (flac -t compare au MD5 du son)
            if (Md5Flac(sortie) != md5 || Lancer(Encodeur(), "-t --silent " + Arg(sortie)) != 0)
            { try { File.Delete(sortie); } catch { } throw new IOException("Vérification : le FLAC tagué ne se décode pas à l'identique"); }
            File.SetLastWriteTimeUtc(sortie, File.GetLastWriteTimeUtc(source));
        }

        static int Lancer(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
            using (var p = Process.Start(psi)) { var e = p.StandardError.ReadToEndAsync(); p.StandardOutput.ReadToEnd(); p.WaitForExit(); e.Wait(); return p.ExitCode; }
        }

        static readonly Dictionary<string, string> NomsVorbis = new Dictionary<string, string>
        {
            ["TIT2"] = "TITLE", ["TPE1"] = "ARTIST", ["TPE2"] = "ALBUMARTIST", ["TALB"] = "ALBUM", ["TCON"] = "GENRE", ["TCOM"] = "COMPOSER",
            ["TBPM"] = "BPM", ["TPUB"] = "PUBLISHER", ["TCOP"] = "COPYRIGHT", ["TPE3"] = "CONDUCTOR", ["TPE4"] = "REMIXER", ["TEXT"] = "LYRICIST",
            ["TIT1"] = "GROUPING", ["TIT3"] = "SUBTITLE", ["TSRC"] = "ISRC", ["TENC"] = "ENCODEDBY", ["TSSE"] = "ENCODER", ["TOPE"] = "ORIGINALARTIST",
            ["TOAL"] = "ORIGINALALBUM", ["TORY"] = "ORIGINALDATE", ["TDOR"] = "ORIGINALDATE", ["TKEY"] = "KEY", ["TLAN"] = "LANGUAGE", ["TMED"] = "MEDIA",
            ["TSOP"] = "ARTISTSORT", ["TSOA"] = "ALBUMSORT", ["TSO2"] = "ALBUMARTISTSORT", ["TSOT"] = "TITLESORT", ["TSOC"] = "COMPOSERSORT",
            ["TCMP"] = "COMPILATION", ["TMOO"] = "MOOD", ["TOWN"] = "OWNER", ["TRSN"] = "RADIOSTATION", ["TDRL"] = "RELEASEDATE",
        };
        static readonly Dictionary<string, string> InfoVorbis = new Dictionary<string, string>
        {
            ["ICMT"] = "COMMENT", ["ICOP"] = "COPYRIGHT", ["ISFT"] = "ENCODER", ["IENG"] = "ENGINEER", ["ICMS"] = "COMMISSIONED", ["ISRC"] = "SOURCE",
            ["ILNG"] = "LANGUAGE", ["IKEY"] = "KEYWORDS", ["IMUS"] = "COMPOSER", ["IWRI"] = "LYRICIST", ["IPUB"] = "PUBLISHER", ["IARL"] = "ARCHIVALLOCATION",
            ["ISBJ"] = "SUBJECT", ["ITCH"] = "TECHNICIAN", ["ISRF"] = "SOURCEFORM", ["IMED"] = "MEDIA", ["IDIT"] = "DIGITIZATIONDATE",
        };
        static readonly HashSet<string> InfoDejaRepris = new HashSet<string> { "INAM", "IART", "IPRD", "iaar", "IAAR", "ITRK", "IPRT", "itrk", "IGNR", "ICRD" };

        static string NomValide(string n)
        {
            var sb = new StringBuilder();
            foreach (var c in n ?? "") if (c >= 0x20 && c <= 0x7D && c != '=') sb.Append(c);
            return sb.ToString().Trim();
        }

        /// <summary>Champs Vorbis du FLAC : toutes les trames texte de la zone ID3 fusionnée, puis les champs INFO qu'elle n'a pas.</summary>
        /// <summary>Champs Vorbis correspondant aux trames d'un tag ID3v2 (texte, commentaires, paroles, liens).</summary>
        public static List<KeyValuePair<string, string>> ChampsDepuisId3(TagLib.Id3v2.Tag t) => ChampsFlac(t, null);

        static List<KeyValuePair<string, string>> ChampsFlac(TagLib.Id3v2.Tag t, Lecture l)
        {
            var r = new List<KeyValuePair<string, string>>();
            void Aj(string k, string v) { k = NomValide(k); if (k.Length > 0 && !string.IsNullOrWhiteSpace(v)) r.Add(new KeyValuePair<string, string>(k, v.TrimEnd('\0'))); }
            foreach (var fr in t.GetFrames())
            {
                var id = fr.FrameId.ToString();
                if (fr is TagLib.Id3v2.UserTextInformationFrame ux) { foreach (var v in ux.Text ?? new string[0]) Aj(ux.Description, v); continue; }
                if (fr is TagLib.Id3v2.TextInformationFrame tx)
                {
                    var vals = tx.Text ?? new string[0];
                    if (id == "TRCK" || id == "TPOS")
                    {
                        var v = vals.FirstOrDefault() ?? ""; var sl = v.Split('/');
                        Aj(id == "TRCK" ? "TRACKNUMBER" : "DISCNUMBER", sl[0].Trim());
                        if (sl.Length > 1) Aj(id == "TRCK" ? "TRACKTOTAL" : "DISCTOTAL", sl[1].Trim());
                    }
                    else if (id == "TDRC" || id == "TYER") { foreach (var v in vals) Aj("DATE", v); }
                    else if (id == "TDAT" || id == "TIME") { }
                    else foreach (var v in vals) Aj(NomsVorbis.TryGetValue(id, out var n) ? n : id, v);
                    continue;
                }
                if (fr is TagLib.Id3v2.CommentsFrame cm)
                {
                    if (string.IsNullOrEmpty(cm.Description)) Aj("COMMENT", cm.Text);
                    else if (!cm.Description.StartsWith("iTun")) Aj("COMMENT:" + cm.Description, cm.Text);
                    continue;
                }
                if (fr is TagLib.Id3v2.UnsynchronisedLyricsFrame ly) { Aj("LYRICS", ly.Text); continue; }
                if (fr is TagLib.Id3v2.UrlLinkFrame ul) { foreach (var v in ul.Text ?? new string[0]) Aj(id == "WXXX" ? "WEBSITE" : id, v); continue; }
            }
            foreach (var kv in l?.InfoBrut ?? new List<KeyValuePair<string, byte[]>>())
            {
                if (InfoDejaRepris.Contains(kv.Key)) continue;
                var n = InfoVorbis.TryGetValue(kv.Key, out var nn) ? nn : kv.Key;
                if (r.Any(k => string.Equals(k.Key, n, StringComparison.OrdinalIgnoreCase))) continue;
                Aj(n, Texte(kv.Value));
            }
            return r;
        }

        public static string Md5Flac(string chemin)
        {
            using (var s = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var h = Octets(s, 0, 4 + 4 + 34);
                if (h.Length < 42 || Encoding.ASCII.GetString(h, 0, 4) != "fLaC" || (h[4] & 0x7F) != 0) return null;
                return BitConverter.ToString(h, 4 + 4 + 18, 16).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
