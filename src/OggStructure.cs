using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static RangeurMusique.Structure;

namespace RangeurMusique
{
    /// <summary>
    /// Ogg (Vorbis, Opus, Speex, FLAC) : chaque page est contrôlée (signature, somme de contrôle CRC, numéros de page).
    /// Défauts réparables : tag ID3 collé devant ou tags ID3v1/APE ajoutés à la fin (non standard), octets étrangers entre les pages
    /// ou à la fin, numéros de page décalés sans page manquante. Pages dont la somme de contrôle est fausse = son abîmé (signalé).
    /// </summary>
    public static class OggStructure
    {
        static readonly uint[] Crc = Enumerable.Range(0, 256).Select(i =>
        {
            uint r = (uint)i << 24; for (int k = 0; k < 8; k++) r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1; return r;
        }).ToArray();

        public static uint CrcPage(byte[] p)
        {
            uint c = 0;
            for (int i = 0; i < p.Length; i++) c = (c << 8) ^ Crc[((c >> 24) & 0xFF) ^ (i >= 22 && i < 26 ? 0u : p[i])];
            return c;
        }

        class Page { public long Pos; public int Taille; public uint Serie, Numero; public bool CrcOk, Derniere; }

        class Etat
        {
            public Diag D = new Diag();
            public List<TagZone> Id3 = new List<TagZone>(), Fin = new List<TagZone>();
            public List<Page> Pages = new List<Page>();
            public bool Renumeroter;
        }

        public static Diag Analyser(string chemin) => Lire(chemin).D;

        /// <summary>Position de la prochaine page, cherchée jusqu'à fin (-1 : aucune).</summary>
        static long PageSuivante(Lecteur l, long de, long fin)
        {
            while (de + 4 <= fin)
            {
                var z = l.Lire(de, Math.Min(fin - de, 1 << 20));
                for (int k = 0; k + 4 <= z.Length; k++) if (z[k] == 'O' && Ascii(z, k, "OggS")) return de + k;
                if (z.Length < 4) break;
                de += z.Length - 3;
            }
            return -1;
        }

        static Etat Lire(string chemin)
        {
            var e = new Etat(); var d = e.D;
            using (var l = new Lecteur(chemin))
            {
                long p = LireId3Tete(l, e.Id3, d);
                if (e.Id3.Count > 0) d.Problemes.Add("tag ID3 collé devant le fichier Ogg (non standard)");
                long fin = LireTagsFin(l, p, e.Fin, d);
                if (e.Fin.Count > 0 && !d.Problemes.Any(x => x.Contains("à la fin"))) d.Problemes.Add("tag " + e.Fin[0].Sorte + " ajouté à la fin du fichier Ogg (non standard)");
                long etrangers = 0, etrangersFin = 0;
                while (p < fin)
                {
                    var h = l.Lire(p, 27);
                    if (h.Length < 27 || !Ascii(h, 0, "OggS") || h[4] != 0)
                    {
                        // octets étrangers : on cherche la page suivante
                        long s = PageSuivante(l, p + 1, fin); bool trouvee = s >= 0; if (!trouvee) s = fin;
                        bool zeros = true;
                        for (long a = p; a < s && zeros; a += 1 << 20) zeros = QueDesZeros(l.Lire(a, Math.Min(1 << 20, s - a)));
                        if (!zeros) { etrangers += s - p; if (!trouvee) etrangersFin = s - p; }
                        p = s; continue;
                    }
                    int n = h[26]; var seg = l.Lire(p + 27, n);
                    int corps = seg.Sum(x => (int)x); int taille = 27 + n + corps;
                    if (p + taille > fin) { d.Abimes.Add("dernière page coupée : fichier incomplet"); d.PourquoiNon = "dernière page coupée"; p = fin; break; }
                    var page = l.Lire(p, taille);
                    var pg = new Page { Pos = p, Taille = taille, Serie = U32le(page, 14), Numero = U32le(page, 18), CrcOk = CrcPage(page) == U32le(page, 22), Derniere = (page[5] & 4) != 0 };
                    e.Pages.Add(pg);
                    // son = contenu des pages après les pages d'en-tête (position 0) : numéros et sommes de contrôle peuvent changer
                    bool entete = d.Son.Count == 0 && U64le(page, 6) == 0;
                    if (!entete) d.Son.Add((p + 27 + n, p + taille));
                    p += taille;
                }
                if (e.Pages.Count == 0) { d.Abimes.Add("aucune page Ogg"); d.PourquoiNon = "pas un fichier Ogg lisible"; return e; }
                if (etrangers > 0) d.Problemes.Add($"{etrangers} octets étrangers entre ou après les pages");
                int mauvais = e.Pages.Count(x => !x.CrcOk);
                if (mauvais > 0) d.Abimes.Add($"{mauvais} page(s) abîmée(s) (somme de contrôle fausse) : son abîmé à ces endroits, laissé tel quel");
                // numéros de page : consécutifs par flux
                int manquantes = 0;
                foreach (var g in e.Pages.GroupBy(x => x.Serie))
                {
                    var l2 = g.ToList(); int sauts = 0, decales = 0;
                    for (int i = 1; i < l2.Count; i++)
                    {
                        long ecart = (long)l2[i].Numero - l2[i - 1].Numero;
                        if (ecart != 1) { if (ecart > 1) sauts++; else decales++; }
                    }
                    manquantes += sauts;
                    if (sauts > 0) d.Abimes.Add($"{sauts} page(s) manquante(s) dans le son");
                    if (decales > 0 && sauts == 0) { d.Problemes.Add("numéros de page en désordre"); e.Renumeroter = true; }
                }
                // des pages manquent et des octets inconnus sont là : ce sont peut-être ces pages, abîmées
                if (etrangers > 0 && manquantes > 0 || etrangersFin > 0 && !e.Pages.Last().Derniere) SonDouteux(d, etrangers);
                if (d.Problemes.Count > 0 && d.PourquoiNon == null) d.Reparable = true;
            }
            return e;
        }

        public static void Reparer(string source, string sortie)
        {
            var e = Lire(source);
            if (e.D.Problemes.Count == 0) throw new IOException("rien à réparer");
            if (!e.D.Reparable) throw new IOException("non réparable : " + e.D.PourquoiNon);
            using (var l = new Lecteur(source))
            using (var o = new FileStream(sortie, FileMode.CreateNew, FileAccess.Write))
            {
                var num = new Dictionary<uint, uint>();
                foreach (var pg in e.Pages)
                {
                    var b = l.Lire(pg.Pos, pg.Taille);
                    if (e.Renumeroter)
                    {
                        uint n = num.TryGetValue(pg.Serie, out var x) ? x + 1 : U32le(b, 18);
                        num[pg.Serie] = n;
                        if (n != U32le(b, 18))
                        {
                            if (!pg.CrcOk) throw new IOException("page abîmée : numéro non corrigé");
                            W32le(b, 18, n); W32le(b, 22, 0); W32le(b, 22, CrcPage(b));
                        }
                    }
                    o.Write(b, 0, b.Length);
                }
            }
            if (e.Id3.Count > 0 || e.Fin.Any(t => t.Sorte.StartsWith("ID3"))) ReporterChamps(e.Id3.Concat(e.Fin.Where(t => t.Sorte.StartsWith("ID3v2"))).ToList(), sortie);
        }
    }
}
