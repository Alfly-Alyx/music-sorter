using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static RangeurMusique.Structure;

namespace RangeurMusique
{
    /// <summary>
    /// Formats « son brut + tags devant/derrière » : APE (Monkey's Audio), WavPack, Musepack, TTA, OptimFROG, AAC brut (ADTS).
    /// Défauts : tags ID3 empilés ou collés devant un format qui n'en veut pas, tags de fin (APE/ID3v1) en double, octets étrangers
    /// entre les tags et le son, blocs WavPack qui ne s'enchaînent plus. Réparation : un seul tag de chaque sorte, son recopié tel quel.
    /// </summary>
    public static class TagsFinStructure
    {
        static readonly Dictionary<string, string[]> Signatures = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { ".ape", new[] { "MAC " } }, { ".wv", new[] { "wvpk" } }, { ".mpc", new[] { "MPCK", "MP+" } },
            { ".tta", new[] { "TTA1", "TTA2" } }, { ".ofr", new[] { "OFR " } }, { ".aac", new string[0] },
        };
        // formats où un tag ID3v2 devant est normal
        static readonly HashSet<string> Id3Permis = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".tta", ".aac", ".mpc" };

        class Etat { public Diag D = new Diag(); public List<TagZone> Tete = new List<TagZone>(), Fin = new List<TagZone>(); public long DebutSon, FinSon; public string Ext; }

        public static Diag Analyser(string chemin) => Lire(chemin).D;

        static int Signature(byte[] z, string ext)
        {
            if (ext == ".aac")
            {
                for (int k = 0; k + 7 <= z.Length; k++)
                    if (z[k] == 0xFF && (z[k + 1] & 0xF6) == 0xF0)
                    {
                        int len = ((z[k + 3] & 3) << 11) | (z[k + 4] << 3) | (z[k + 5] >> 5);
                        if (len >= 7 && k + len + 2 <= z.Length && z[k + len] == 0xFF && (z[k + len + 1] & 0xF6) == 0xF0) return k;
                        if (len >= 7 && k + len == z.Length) return k;
                    }
                return -1;
            }
            foreach (var s in Signatures[ext]) for (int k = 0; k + s.Length <= z.Length; k++) if (Ascii(z, k, s)) return k;
            return -1;
        }

        static Etat Lire(string chemin)
        {
            var e = new Etat { Ext = Path.GetExtension(chemin).ToLowerInvariant() }; var d = e.D;
            using (var l = new Lecteur(chemin))
            {
                long p = LireId3Tete(l, e.Tete, d);
                if (e.Tete.Count > 0 && !Id3Permis.Contains(e.Ext)) d.Problemes.Add("tag ID3 collé devant (non standard pour ce format)");
                long fin = LireTagsFin(l, p, e.Fin, d);
                var z = l.Lire(p, Math.Min(fin - p, 1 << 20));
                int k = Signature(z, e.Ext);
                if (k < 0) { d.Abimes.Add("début du son introuvable"); d.PourquoiNon = "son introuvable"; return e; }
                if (k > 0 && !QueDesZeros(z.Take(k).ToArray())) { d.Problemes.Add($"{k} octets étrangers entre les tags et le son"); if (k > MaxOctetsInconnus) SonDouteux(d, k); }
                e.DebutSon = p + k; e.FinSon = fin;
                if (e.Ext == ".wv")
                {
                    // blocs WavPack : « wvpk » + taille, qui doivent s'enchaîner jusqu'à la fin
                    long q = e.DebutSon;
                    while (q + 8 <= fin)
                    {
                        var h = l.Lire(q, 8);
                        if (!Ascii(h, 0, "wvpk")) break;
                        q += 8 + U32le(h, 4);
                    }
                    if (q > fin) d.Abimes.Add("dernier bloc de son coupé : fichier incomplet");
                    else if (q < fin)
                    {
                        var reste = l.Lire(q, fin - q);
                        int s = Signature(reste, ".wv");
                        if (s >= 0) d.Abimes.Add("blocs de son illisibles au milieu (laissés tels quels)");
                        else if (!QueDesZeros(reste)) { d.Problemes.Add($"{fin - q} octets étrangers après le son"); e.FinSon = q; if (fin - q > MaxOctetsInconnus) SonDouteux(d, fin - q); }
                    }
                }
                d.Son.Add((e.DebutSon, e.FinSon));
                if (d.Problemes.Count > 0 && d.PourquoiNon == null) d.Reparable = true;
            }
            return e;
        }

        public static void Reparer(string source, string sortie)
        {
            var e = Lire(source);
            if (e.D.Problemes.Count == 0) throw new IOException("rien à réparer");
            if (!e.D.Reparable) throw new IOException("non réparable : " + e.D.PourquoiNon);
            bool garderId3 = Id3Permis.Contains(e.Ext);
            using (var l = new Lecteur(source))
            using (var o = new FileStream(sortie, FileMode.CreateNew, FileAccess.Write))
            {
                if (garderId3) { var t = FusionId3(e.Tete); o.Write(t, 0, t.Length); }
                l.Copier(e.DebutSon, e.FinSon, o);
                foreach (var t in TagsFinGardes(e.Fin)) o.Write(t.Octets, 0, t.Octets.Length);
            }
            if (!garderId3 && e.Tete.Count > 0) ReporterChamps(e.Tete, sortie);
        }
    }
}
