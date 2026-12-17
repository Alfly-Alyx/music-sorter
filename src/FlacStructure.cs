using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace RangeurMusique
{
    /// <summary>
    /// Contrôle de la structure des FLAC (blocs d'informations puis son) et réparation sans toucher au son.
    /// Cas reconnus :
    ///  - tag ID3 collé devant le FLAC (non standard, beaucoup de lecteurs refusent alors le fichier ou ses tags) ;
    ///  - dernier bloc d'informations non marqué « dernier » : le début du son est lu comme un bloc invalide
    ///    (souvent de plusieurs Mo), et un logiciel de tags a ensuite écrit ses blocs au milieu du son ;
    ///  - premier octet du son modifié par un logiciel de tags (0xFF devenu 0x7F) ;
    ///  - blocs de longueur impossible.
    /// La réparation n'est gardée que si le décodage complet du nouveau fichier (encodeur officiel) donne exactement
    /// le nombre d'échantillons annoncé, sans erreur (et la bonne empreinte MD5 quand le fichier en a une).
    /// </summary>
    public static class FlacStructure
    {
        public class Bloc { public long Pos; public int Type; public int Longueur; public bool Dernier; public byte[] Contenu; }

        public class Diagnostic
        {
            public List<string> Problemes = new List<string>();
            public bool Reparable;
            public string PourquoiNon;
            internal long DebutFlac;              // position de « fLaC »
            internal byte[] Id3Devant;            // tag ID3 placé avant « fLaC »
            internal List<Bloc> Blocs = new List<Bloc>();        // blocs valides, dans l'ordre (les plus récents en dernier)
            internal List<(long Debut, long Fin)> Son = new List<(long, long)>(); // morceaux de son à recopier
            internal bool PremierOctetFF;          // remettre 0xFF au début du son
            internal long Echantillons; internal int Canaux, Bits, Frequence; internal string Md5;
            public string Texte => string.Join(" ; ", Problemes);
        }

        // ---------------- Lecture ----------------

        static readonly byte[] Crc8Table = Enumerable.Range(0, 256).Select(i =>
        {
            int c = i; for (int k = 0; k < 8; k++) c = (c & 0x80) != 0 ? ((c << 1) ^ 0x07) & 0xFF : (c << 1) & 0xFF; return (byte)c;
        }).ToArray();

        /// <summary>En-tête de trame FLAC valide à cette position (synchro + CRC-8). premier = octet à utiliser à la place du premier.</summary>
        static bool EnTeteTrame(byte[] b, int p, byte premier, out long numero)
        {
            numero = -1;
            if (p + 6 > b.Length || premier != 0xFF || (b[p + 1] & 0xFE) != 0xF8) return false;
            int bs = b[p + 2] >> 4, sr = b[p + 2] & 0x0F, ch = b[p + 3] >> 4, ss = (b[p + 3] >> 1) & 7;
            if (bs == 0 || sr == 15 || ch > 10 || ss == 3 || (b[p + 3] & 1) != 0) return false;
            int q = p + 4;
            // numéro de trame/échantillon codé « UTF-8 »
            int c0 = b[q]; int n;
            if ((c0 & 0x80) == 0) n = 0; else if ((c0 & 0xE0) == 0xC0) n = 1; else if ((c0 & 0xF0) == 0xE0) n = 2; else if ((c0 & 0xF8) == 0xF0) n = 3;
            else if ((c0 & 0xFC) == 0xF8) n = 4; else if ((c0 & 0xFE) == 0xFC) n = 5; else if (c0 == 0xFE) n = 6; else return false;
            if (q + 1 + n >= b.Length) return false;
            long v = n == 0 ? c0 : c0 & (0x3F >> n);
            for (int k = 1; k <= n; k++) { if ((b[q + k] & 0xC0) != 0x80) return false; v = (v << 6) | (long)(b[q + k] & 0x3F); }
            q += 1 + n;
            if (bs == 6) q += 1; else if (bs == 7) q += 2;
            if (sr == 12) q += 1; else if (sr == 13 || sr == 14) q += 2;
            if (q >= b.Length) return false;
            byte crc = Crc8Table[premier];
            for (int k = p + 1; k < q; k++) crc = Crc8Table[crc ^ b[k]];
            if (crc != b[q]) return false;
            numero = v;
            return true;
        }

        /// <summary>Lit la structure (sans décoder le son). null si le fichier n'est pas un FLAC lisible du tout.</summary>
        public static Diagnostic Lire(string chemin)
        {
            var d = new Diagnostic();
            long taille = new FileInfo(chemin).Length;
            using (var fs = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                byte[] Lire(long pos, int n) { var r = new byte[Math.Max(0, (int)Math.Min(n, taille - pos))]; fs.Position = pos; int lu = 0; while (lu < r.Length) { int k = fs.Read(r, lu, r.Length - lu); if (k <= 0) break; lu += k; } return r; }
                var tete = Lire(0, 10);
                long p0 = 0;
                if (tete.Length == 10 && tete[0] == 'I' && tete[1] == 'D' && tete[2] == '3')
                {
                    long n = (tete[6] << 21) | (tete[7] << 14) | (tete[8] << 7) | tete[9];
                    p0 = 10 + n + ((tete[5] & 0x10) != 0 ? 10 : 0);
                    d.Id3Devant = Lire(0, (int)Math.Min(p0, 16 << 20));
                    d.Problemes.Add("tag ID3 placé devant le FLAC");
                }
                var m = Lire(p0, 4);
                if (m.Length < 4 || Encoding.ASCII.GetString(m) != "fLaC") return null;
                d.DebutFlac = p0;
                long p = p0 + 4;
                long debutSon = -1;
                Bloc invalide = null;
                while (p + 4 <= taille)
                {
                    var h = Lire(p, 4);
                    int type = h[0] & 0x7F; bool dernier = (h[0] & 0x80) != 0; int L = (h[1] << 16) | (h[2] << 8) | h[3];
                    // le début du son lu comme un bloc ?
                    var t = Lire(p, 32);
                    if (d.Blocs.Count > 0 && (EnTeteTrame(t, 0, t[0], out _) || (t[0] == 0x7F && EnTeteTrame(t, 0, 0xFF, out _))))
                    {
                        d.Problemes.Add("le dernier bloc d'informations n'est pas marqué comme tel");
                        if (t[0] == 0x7F) { d.PremierOctetFF = true; d.Problemes.Add("premier octet du son modifié"); invalide = new Bloc { Pos = p, Type = type, Longueur = L }; }
                        debutSon = p; break;
                    }
                    if (type > 6 || p + 4 + L > taille || (d.Blocs.Count == 0 && type != 0))
                    {
                        d.Problemes.Add(type > 6 ? $"bloc d'informations invalide (type {type}, {L / 1024} Ko)" : "bloc d'informations de longueur impossible");
                        invalide = new Bloc { Pos = p, Type = type, Longueur = L };
                        break;
                    }
                    d.Blocs.Add(new Bloc { Pos = p, Type = type, Longueur = L, Dernier = dernier, Contenu = L <= (16 << 20) ? Lire(p + 4, L) : null });
                    p += 4 + L;
                    if (dernier) { debutSon = p; break; }
                }
                if (d.Blocs.Count == 0 || d.Blocs[0].Type != 0 || d.Blocs[0].Longueur != 34 || d.Blocs[0].Contenu == null)
                { d.Problemes.Add("pas de bloc STREAMINFO"); d.PourquoiNon = "informations de base (STREAMINFO) absentes"; return d; }
                var si = d.Blocs[0].Contenu;
                d.Frequence = (si[10] << 12) | (si[11] << 4) | (si[12] >> 4);
                d.Canaux = ((si[12] >> 1) & 7) + 1;
                d.Bits = (((si[12] & 1) << 4) | (si[13] >> 4)) + 1;
                d.Echantillons = ((long)(si[13] & 0x0F) << 32) | ((long)si[14] << 24) | ((long)si[15] << 16) | ((long)si[16] << 8) | si[17];
                var md5 = si.Skip(18).Take(16).ToArray();
                d.Md5 = md5.All(x => x == 0) ? null : BitConverter.ToString(md5).Replace("-", "").ToLowerInvariant();

                if (invalide != null && debutSon < 0)
                {
                    // bloc invalide : le son commence-t-il là (octet 0x7F) ?
                    var t = Lire(invalide.Pos, 32);
                    if (t.Length >= 6 && (t[0] == 0xFF || t[0] == 0x7F) && EnTeteTrame(t, 0, 0xFF, out long num) && num == 0)
                    { debutSon = invalide.Pos; d.PremierOctetFF = t[0] != 0xFF; if (d.PremierOctetFF) d.Problemes.Add("premier octet du son modifié"); }
                }
                if (debutSon < 0)
                {
                    // chercher la première trame (numéro 0) dans les 64 Ko qui suivent
                    long depart = invalide?.Pos ?? p;
                    var zone = Lire(depart, 65536);
                    for (int k = 0; k + 6 < zone.Length; k++)
                        if ((zone[k] == 0xFF || zone[k] == 0x7F) && EnTeteTrame(zone, k, 0xFF, out long num) && num == 0)
                        { debutSon = depart + k; d.PremierOctetFF = zone[k] != 0xFF; break; }
                }
                if (debutSon < 0) { d.PourquoiNon = "début du son introuvable"; return d; }
                else
                {
                    var t0 = Lire(debutSon, 32);
                    if (!EnTeteTrame(t0, 0, 0xFF, out long n0) || n0 != 0) { d.PourquoiNon = "début du son introuvable"; return d; }
                }

                // blocs écrits au milieu du son : un logiciel a pris le début du son pour un bloc de longueur L
                // et a écrit ses propres blocs juste après (position debutSon + 4 + L)
                long finSon = taille;
                // tags ID3v1 / APE ajoutés à la fin par un logiciel de tags MP3 (non standard dans un FLAC)
                using (var lt = new Structure.Lecteur(chemin))
                {
                    var fin = new List<Structure.TagZone>(); var dt = new Structure.Diag();
                    long f0 = Structure.LireTagsFin(lt, debutSon + 1, fin, dt);
                    if (fin.Count > 0) { finSon = f0; d.Problemes.Add("tag " + string.Join(" + ", fin.Select(x => x.Sorte)) + " ajouté à la fin du FLAC (non standard)"); }
                }
                d.Son.Add((debutSon, finSon));
                if (invalide != null && invalide.Pos == debutSon)
                {
                    long x = invalide.Pos + 4 + invalide.Longueur;
                    var insérés = new List<Bloc>(); long q = x; bool fini = false;
                    while (q + 4 <= taille && insérés.Count < 64)
                    {
                        var h = Lire(q, 4);
                        int type = h[0] & 0x7F; bool dernier = (h[0] & 0x80) != 0; int L = (h[1] << 16) | (h[2] << 8) | h[3];
                        if (type == 0 || type > 6 || q + 4 + L > taille) break;
                        insérés.Add(new Bloc { Pos = q, Type = type, Longueur = L, Dernier = dernier, Contenu = Lire(q + 4, L) });
                        q += 4 + L;
                        if (dernier) { fini = true; break; }
                    }
                    if (fini && insérés.Count > 0)
                    {
                        d.Problemes.Add($"{insérés.Count} blocs de tags écrits au milieu du son");
                        d.Son = new List<(long, long)> { (debutSon, x), (q, finSon) };
                        d.Blocs.AddRange(insérés);
                    }
                }
                if (d.Problemes.Count == 0) return d;
                if (d.Echantillons <= 0 && d.Md5 == null) { d.PourquoiNon = "le fichier n'annonce ni nombre d'échantillons ni empreinte : vérification impossible"; return d; }
                d.Reparable = true;
                return d;
            }
        }

        // ---------------- Réparation ----------------

        /// <summary>Écrit le FLAC remis en ordre dans sortie, puis le vérifie (décodage complet). Exception si quoi que ce soit ne va pas.</summary>
        public static void Reparer(string source, string sortie)
        {
            var d = Lire(source);
            if (d == null) throw new IOException("pas un FLAC");
            if (d.Problemes.Count == 0) throw new IOException("rien à réparer");
            if (!d.Reparable) throw new IOException("non réparable : " + d.PourquoiNon);

            // blocs gardés : STREAMINFO, puis pour chaque sorte le plus récent (tags, table de recherche…), toutes les pochettes différentes
            var blocs = new List<Bloc> { d.Blocs[0] };
            foreach (var type in new[] { 3, 4, 5 })
            {
                var b = d.Blocs.Skip(1).LastOrDefault(x => x.Type == type && x.Contenu != null);
                if (b != null) blocs.Add(b);
            }
            foreach (var b in d.Blocs.Skip(1).Where(x => x.Type == 2 && x.Contenu != null)) blocs.Add(b);
            var vues = new HashSet<string>();
            var pochettes = d.Blocs.Skip(1).Where(x => x.Type == 6 && x.Contenu != null).Reverse()
                .Where(x => vues.Add(Convert.ToBase64String(System.Security.Cryptography.SHA1.Create().ComputeHash(x.Contenu)))).Reverse();
            blocs.AddRange(pochettes);
            // tags ID3 placés devant : leurs champs absents des tags FLAC sont repris
            byte[] tagsId3 = null;
            if (d.Id3Devant != null)
            {
                try
                {
                    var id3 = new TagLib.Id3v2.Tag(new TagLib.ByteVector(d.Id3Devant));
                    var vc = blocs.FirstOrDefault(x => x.Type == 4);
                    var xc = vc != null ? new TagLib.Ogg.XiphComment(new TagLib.ByteVector(vc.Contenu)) : new TagLib.Ogg.XiphComment();
                    foreach (var kv in Wav.ChampsDepuisId3(id3).GroupBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                        if (xc.GetField(kv.Key) == null || xc.GetField(kv.Key).Length == 0) xc.SetField(kv.Key, kv.Select(k => k.Value).ToArray());
                    tagsId3 = xc.Render(false).Data;
                    if (!blocs.Any(x => x.Type == 6))
                        foreach (var pic in id3.Pictures ?? new TagLib.IPicture[0])
                            blocs.Add(new Bloc { Type = 6, Contenu = new TagLib.Flac.Picture(pic).Render().Data });
                }
                catch { tagsId3 = null; }
            }

            using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var o = new FileStream(sortie, FileMode.CreateNew, FileAccess.Write))
            {
                o.Write(Encoding.ASCII.GetBytes("fLaC"), 0, 4);
                void Ecrire(int type, byte[] c, bool dernier)
                {
                    o.WriteByte((byte)((dernier ? 0x80 : 0) | type));
                    o.WriteByte((byte)(c.Length >> 16)); o.WriteByte((byte)(c.Length >> 8)); o.WriteByte((byte)c.Length);
                    o.Write(c, 0, c.Length);
                }
                foreach (var b in blocs) Ecrire(b.Type, b.Type == 4 && tagsId3 != null ? tagsId3 : b.Contenu, false);
                if (tagsId3 != null && !blocs.Any(x => x.Type == 4)) Ecrire(4, tagsId3, false);
                Ecrire(1, new byte[8192], true); // marge pour les tags : les logiciels de tags n'ont pas à tout réécrire
                bool premier = true;
                var buf = new byte[1 << 20];
                foreach (var (debut, fin) in d.Son)
                {
                    src.Position = debut; long reste = fin - debut;
                    while (reste > 0)
                    {
                        int r = src.Read(buf, 0, (int)Math.Min(buf.Length, reste)); if (r <= 0) throw new IOException("lecture incomplète");
                        if (premier) { if (d.PremierOctetFF) buf[0] = 0xFF; premier = false; }
                        o.Write(buf, 0, r); reste -= r;
                    }
                }
            }
            File.SetLastWriteTimeUtc(sortie, File.GetLastWriteTimeUtc(source));
            try { Verifier(sortie, d); }
            catch { try { File.Delete(sortie); } catch { } throw; }
        }

        /// <summary>Décodage complet par l'encodeur officiel : aucune erreur, nombre d'échantillons = celui annoncé, empreinte MD5 vérifiée par flac.</summary>
        static void Verifier(string chemin, Diagnostic d)
        {
            var v = Lire(chemin);
            if (v == null || v.Problemes.Count > 0) throw new IOException("Vérification : la structure réécrite n'est pas propre (" + (v?.Texte ?? "illisible") + ")");
            var psi = new ProcessStartInfo(Wav.Encodeur(), "-d -c --silent --force-raw-format --endian=little --sign=signed \"" + chemin + "\"")
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            long octets = 0; string err; int code;
            using (var p = Process.Start(psi))
            {
                var e = p.StandardError.ReadToEndAsync();
                var s = p.StandardOutput.BaseStream; var buf = new byte[1 << 20]; int r;
                while ((r = s.Read(buf, 0, buf.Length)) > 0) octets += r;
                p.WaitForExit(); err = e.Result; code = p.ExitCode;
            }
            if (code != 0 || err.IndexOf("MD5", StringComparison.OrdinalIgnoreCase) >= 0 && err.IndexOf("mismatch", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new IOException("Vérification : le son ne se décode pas sans erreur (" + err.Trim() + ")");
            int parEch = d.Canaux * ((d.Bits + 7) / 8);
            if (d.Echantillons > 0 && octets != d.Echantillons * parEch)
                throw new IOException($"Vérification : {octets / parEch} échantillons décodés au lieu de {d.Echantillons}");
        }
    }
}
