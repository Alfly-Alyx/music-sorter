using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static RangeurMusique.Structure;

namespace RangeurMusique
{
    /// <summary>
    /// MP3 / MP2 : tags ID3 empilés, octets étrangers entre les tags et le son (reste d'en-tête Xing/LAME écrasé, en-tête WAV collé…),
    /// octets étrangers après le son, tags de fin en double, en-tête de durée absent d'un MP3 à débit variable.
    /// Réparation : un seul tag ID3 (fusion des champs), son recopié tel quel trame par trame, tags de fin dédoublonnés,
    /// en-tête de durée (Xing) reconstruit si le débit est variable et qu'il manque. Vérification : trames identiques (SHA-256).
    /// </summary>
    public static class Mp3Structure
    {
        static readonly int[][] Debits = {
            new[] { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448 },   // MPEG1 couche 1
            new[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 },      // MPEG1 couche 2
            new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 },       // MPEG1 couche 3
            new[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256 },      // MPEG2 couche 1
            new[] { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 },          // MPEG2 couches 2 et 3
        };
        static readonly int[][] Frequences = { new[] { 11025, 12000, 8000 }, null, new[] { 22050, 24000, 16000 }, new[] { 44100, 48000, 32000 } };

        public struct Trame { public int Longueur, Version, Couche, Debit, Freq, Canaux; public bool Valide => Longueur > 0; }

        public static Trame LireTrame(byte[] b, int p)
        {
            var t = new Trame();
            if (p + 4 > b.Length || b[p] != 0xFF || (b[p + 1] & 0xE0) != 0xE0) return t;
            int ver = (b[p + 1] >> 3) & 3, couche = (b[p + 1] >> 1) & 3, bi = b[p + 2] >> 4, fi = (b[p + 2] >> 2) & 3, pad = (b[p + 2] >> 1) & 1;
            if (ver == 1 || couche == 0 || bi == 0 || bi == 15 || fi == 3) return t;
            int L = couche == 3 ? 1 : couche == 2 ? 2 : 3;
            int table = ver == 3 ? L - 1 : (L == 1 ? 3 : 4);
            int debit = Debits[table][bi] * 1000, freq = Frequences[ver][fi];
            int len;
            if (L == 1) len = (12 * debit / freq + pad) * 4;
            else if (L == 3 && ver != 3) len = 72 * debit / freq + pad;
            else len = 144 * debit / freq + pad;
            t.Longueur = len; t.Version = ver; t.Couche = L; t.Debit = debit / 1000; t.Freq = freq; t.Canaux = (b[p + 3] >> 6) == 3 ? 1 : 2;
            return t;
        }

        static bool Compatibles(Trame a, Trame b) => a.Valide && b.Valide && a.Version == b.Version && a.Couche == b.Couche && a.Freq == b.Freq;

        /// <summary>Première position où commencent au moins 4 trames qui s'enchaînent (ou 2 si le fichier s'arrête là).</summary>
        static int Synchro(byte[] z, int depuis)
        {
            for (int k = depuis; k + 4 <= z.Length; k++)
            {
                if (z[k] != 0xFF) continue;
                var t = LireTrame(z, k); if (!t.Valide) continue;
                int q = k + t.Longueur, n = 1;
                while (n < 4)
                {
                    if (q == z.Length && n >= 2) { n = 4; break; }
                    var u = LireTrame(z, q); if (!Compatibles(t, u)) break;
                    q += u.Longueur; n++;
                }
                if (n >= 4) return k;
            }
            return -1;
        }

        /// <summary>Prochaine suite de trames, cherchée jusqu'à fin par morceaux de 4 Mo qui se recouvrent (-1 : aucune).</summary>
        static long SynchroFichier(Lecteur l, long de, long fin)
        {
            const int recouvrement = 1 << 16;
            while (de + 4 <= fin)
            {
                var z = l.Lire(de, Math.Min(fin - de, 4 << 20));
                int k = Synchro(z, 0);
                if (k >= 0) return de + k;
                if (de + z.Length >= fin || z.Length <= recouvrement) break;
                de += z.Length - recouvrement;
            }
            return -1;
        }

        static int OffsetXing(Trame t) => 4 + (t.Version == 3 ? (t.Canaux == 1 ? 17 : 32) : (t.Canaux == 1 ? 9 : 17));

        static bool EstXing(byte[] f, Trame t)
        {
            if (t.Couche != 3) return false;
            int o = OffsetXing(t);
            return Ascii(f, o, "Xing") || Ascii(f, o, "Info") || Ascii(f, 36, "VBRI");
        }

        public class Etat
        {
            public Diag D = new Diag();
            public List<TagZone> Tete = new List<TagZone>(), Fin = new List<TagZone>();
            public long DebutSon, FinSon;     // trames (et ce qui est au milieu, recopié tel quel)
            public long PremiereAudio;         // première trame de son (après l'éventuelle trame Xing)
            public List<long> Positions = new List<long>(); // début de chaque trame de son
            public bool Xing, Variable;
            public Trame Modele;
            public IEnumerable<(long, long)> ZonesSon => new[] { (PremiereAudio, FinSon) };
        }

        public static Diag Analyser(string chemin) => Lire(chemin).D;

        public static Etat Lire(string chemin)
        {
            var e = new Etat(); var d = e.D;
            using (var l = new Lecteur(chemin))
            {
                long p = LireId3Tete(l, e.Tete, d);
                long finTags = LireTagsFin(l, p, e.Fin, d);
                // début du son : première suite de trames, dans les 4 Mo qui suivent les tags
                var z = l.Lire(p, Math.Min(4 << 20, finTags - p));
                int k = Synchro(z, 0);
                if (k < 0) { d.PourquoiNon = "aucune trame MP3 trouvée"; d.Abimes.Add("aucune trame de son reconnue"); return e; }
                if (k > 0)
                {
                    var avant = z.Take(k).ToArray();
                    if (!QueDesZeros(avant))
                    {
                        string quoi = Ascii(avant, 0, "RIFF") ? "en-tête WAV (RIFF) collé devant le son"
                            : Contient(avant, "LAME") || Contient(avant, "Xing") || Contient(avant, "Info") ? "reste d'un en-tête de durée (Xing/LAME) écrasé par les tags"
                            : Ascii(avant, 0, "ID3") ? "tag ID3 abîmé devant le son" : "octets inconnus";
                        d.Problemes.Add($"{k} octets étrangers entre les tags et le son ({quoi})");
                        if (k > MaxOctetsInconnus && quoi == "octets inconnus") SonDouteux(d, k);
                    }
                }
                e.DebutSon = p + k;
                // parcours des trames jusqu'aux tags de fin
                long pos = e.DebutSon; var buf = new byte[0]; long bufPos = 0;
                byte[] Bloc(long at, int n)
                {
                    if (at < bufPos || at + n > bufPos + buf.Length) { bufPos = at; buf = l.Lire(at, Math.Max(n, 1 << 20)); }
                    var r = new byte[Math.Min(n, (int)Math.Max(0, bufPos + buf.Length - at))]; Array.Copy(buf, at - bufPos, r, 0, r.Length); return r;
                }
                var premiere = Bloc(pos, 4); e.Modele = LireTrame(premiere, 0);
                int debitPrec = -1; bool premiereTrame = true;
                while (pos + 4 <= finTags)
                {
                    var h = Bloc(pos, 4);
                    var t = LireTrame(h, 0);
                    if (!Compatibles(e.Modele, t) || pos + t.Longueur > finTags)
                    {
                        if (t.Valide && Compatibles(e.Modele, t) && pos + t.Longueur > finTags) { pos = finTags; break; } // dernière trame coupée : gardée telle quelle
                        // illisible : encore du son plus loin (son abîmé au milieu), ou des octets étrangers à la fin ?
                        long suite = SynchroFichier(l, pos + 1, finTags);
                        if (suite >= 0)
                        {
                            long s = suite - pos;
                            d.Abimes.Add($"{s} octets illisibles au milieu du son (laissés tels quels)");
                            pos += s; continue;
                        }
                        if (!QueDesZeros(l.Lire(pos, finTags - pos)))
                        {
                            d.Problemes.Add($"{finTags - pos} octets étrangers après le son");
                            if (finTags - pos > MaxOctetsInconnus) SonDouteux(d, finTags - pos);
                        }
                        break;
                    }
                    if (premiereTrame)
                    {
                        premiereTrame = false;
                        if (EstXing(Bloc(pos, t.Longueur), t)) { e.Xing = true; pos += t.Longueur; continue; }
                    }
                    e.Positions.Add(pos);
                    if (debitPrec >= 0 && t.Debit != debitPrec) e.Variable = true;
                    debitPrec = t.Debit;
                    pos += t.Longueur;
                }
                e.FinSon = Math.Min(pos, finTags);
                if (e.FinSon < finTags && d.Problemes.All(x => !x.Contains("après le son"))) e.FinSon = finTags; // que des zéros : gardés
                e.PremiereAudio = e.Positions.Count > 0 ? e.Positions[0] : e.DebutSon;
                if (e.Variable && !e.Xing && e.Modele.Couche == 3 && e.Positions.Count > 0)
                    d.Problemes.Add("débit variable sans en-tête de durée (Xing) : durée et avance rapide fausses dans les lecteurs");
                d.Son.Add((e.PremiereAudio, e.FinSon));
                if (d.Problemes.Count > 0 && d.PourquoiNon == null) d.Reparable = true;
            }
            return e;
        }

        static bool Contient(byte[] b, string s) { for (int i = 0; i + s.Length <= b.Length; i++) if (Ascii(b, i, s)) return true; return false; }

        public static void Reparer(string source, string sortie)
        {
            var e = Lire(source);
            if (e.D.Problemes.Count == 0) throw new IOException("rien à réparer");
            if (!e.D.Reparable) throw new IOException("non réparable : " + e.D.PourquoiNon);
            var id3 = FusionId3(e.Tete);
            var fin = TagsFinGardes(e.Fin);
            long debutSortie;
            using (var l = new Lecteur(source))
            using (var o = new FileStream(sortie, FileMode.CreateNew, FileAccess.Write))
            {
                o.Write(id3, 0, id3.Length);
                if (e.Xing) l.Copier(e.DebutSon, e.PremiereAudio, o);      // trame Xing d'origine gardée
                else if (e.Variable && e.Modele.Couche == 3)
                {
                    var x = TrameXing(e, l);
                    o.Write(x, 0, x.Length);
                }
                debutSortie = o.Position;
                l.Copier(e.PremiereAudio, e.FinSon, o);
                foreach (var t in fin) o.Write(t.Octets, 0, t.Octets.Length);
            }
            VerifierSon(source, e.ZonesSon, sortie, new[] { (debutSortie, debutSortie + (e.FinSon - e.PremiereAudio)) });
            var v = Lire(sortie);
            if (v.Positions.Count != e.Positions.Count) throw new IOException($"Vérification : {v.Positions.Count} trames au lieu de {e.Positions.Count}");
        }

        /// <summary>Trame « Xing » (silencieuse) qui annonce le nombre de trames, d'octets et la table de recherche.</summary>
        static byte[] TrameXing(Etat e, Lecteur l)
        {
            var m = l.Lire(e.PremiereAudio, 4);
            var t = e.Modele; int o = OffsetXing(t); int besoin = o + 4 + 4 + 4 + 4 + 100;
            int ver = (m[1] >> 3) & 3; int table = ver == 3 ? 2 : 4;
            for (int bi = 1; bi < 15; bi++)
            {
                var h = new byte[] { 0xFF, (byte)(m[1] | 1), (byte)((bi << 4) | (m[2] & 0x0C)), m[3] }; // sans CRC, sans bourrage, même fréquence/canaux
                var tr = LireTrame(h, 0);
                if (tr.Longueur < besoin) continue;
                var f = new byte[tr.Longueur]; Array.Copy(h, f, 4);
                f[o] = (byte)'X'; f[o + 1] = (byte)'i'; f[o + 2] = (byte)'n'; f[o + 3] = (byte)'g';
                W32be(f, o + 4, 7); // trames + octets + table
                long octetsSon = e.FinSon - e.PremiereAudio;
                W32be(f, o + 8, (uint)e.Positions.Count);
                W32be(f, o + 12, (uint)(octetsSon + f.Length));
                for (int i = 0; i < 100; i++)
                {
                    long pos = e.Positions[(int)((long)i * e.Positions.Count / 100)] - e.PremiereAudio + f.Length;
                    f[o + 16 + i] = (byte)Math.Min(255, pos * 256 / (octetsSon + f.Length));
                }
                return f;
            }
            throw new IOException("en-tête de durée impossible à construire");
        }
    }
}
