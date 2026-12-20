using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static RangeurMusique.Structure;

namespace RangeurMusique
{
    /// <summary>
    /// M4A / MP4 (AAC, ALAC) : tag ID3 collé devant (non standard), octets étrangers à la fin, positions du son (stco/co64)
    /// décalées par un logiciel de tags qui a changé la taille de l'index sans les corriger.
    /// Réparation : ID3 retiré (champs recopiés dans les tags iTunes), fin nettoyée, positions recalculées seulement si le
    /// décalage retrouvé fait tomber chaque bloc de son exactement dans les données. Vérification : données audio (mdat) identiques.
    /// </summary>
    public static class Mp4Structure
    {
        class Atome { public long Pos, Taille; public int Entete; public string Type; }

        static List<Atome> Atomes(Lecteur l, long debut, long fin, out long arret, out string erreur)
        {
            var r = new List<Atome>(); long p = debut; erreur = null;
            while (p + 8 <= fin)
            {
                var h = l.Lire(p, 16);
                long t = U32be(h, 0); int ent = 8; var type = System.Text.Encoding.ASCII.GetString(h, 4, 4);
                if (!type.All(c => c >= 32 && c < 127)) { erreur = "type illisible"; break; }
                if (t == 1) { if (h.Length < 16) { erreur = "taille illisible"; break; } t = (long)U64be(h, 8); ent = 16; }
                else if (t == 0) t = fin - p;
                if (t < ent) { erreur = "taille impossible"; break; }
                r.Add(new Atome { Pos = p, Taille = t, Entete = ent, Type = type });
                if (p + t > fin) { erreur = "plus long que le fichier"; p += t; break; }
                p += t;
            }
            arret = p;
            return r;
        }

        class Table { public long Pos; public bool Co64; public long[] Offsets; public long[] TaillesBlocs; }

        class Etat
        {
            public Diag D = new Diag();
            public List<TagZone> Id3 = new List<TagZone>();
            public long Debut, Fin;          // atomes valides
            public List<(long, long)> Mdat = new List<(long, long)>();
            internal List<Table> Tables = new List<Table>();
            public long Decalage;            // à ajouter aux positions du son
        }

        public static Diag Analyser(string chemin) => Lire(chemin).D;

        static Etat Lire(string chemin)
        {
            var e = new Etat(); var d = e.D;
            using (var l = new Lecteur(chemin))
            {
                long p = LireId3Tete(l, e.Id3, d);
                if (e.Id3.Count > 0 && !d.Problemes.Any(x => x.Contains("ID3"))) d.Problemes.Add("tag ID3 collé devant le fichier (non standard)");
                else if (e.Id3.Count > 0) d.Problemes.Add("tags ID3 collés devant le fichier (non standard)");
                e.Debut = p;
                var top = Atomes(l, p, l.Taille, out long arret, out string err);
                if (top.Count == 0 || top[0].Type != "ftyp" && top[0].Type != "moov" && top[0].Type != "free" && top[0].Type != "wide")
                { d.Abimes.Add("ce n'est pas un fichier MP4/M4A lisible"); d.PourquoiNon = "structure illisible"; return e; }
                e.Fin = Math.Min(arret, l.Taille);
                if (err == "plus long que le fichier")
                {
                    var der = top.Last();
                    if (der.Type == "mdat") d.Abimes.Add("son coupé : le fichier est incomplet");
                    else { d.Abimes.Add($"atome « {der.Type} » plus long que le fichier"); }
                    d.PourquoiNon = "fichier incomplet";
                }
                else if (arret < l.Taille)
                {
                    var reste = l.Lire(arret, l.Taille - arret);
                    var tagsFin = new List<TagZone>(); var dd = new Diag();
                    if (!QueDesZeros(reste)) d.Problemes.Add($"{l.Taille - arret} octets étrangers à la fin");
                }
                foreach (var a in top.Where(x => x.Type == "mdat")) e.Mdat.Add((a.Pos + a.Entete, Math.Min(a.Pos + a.Taille, l.Taille)));
                d.Son.AddRange(e.Mdat);
                var moov = top.FirstOrDefault(x => x.Type == "moov");
                if (moov == null) { d.Abimes.Add("index du son (moov) absent : fichier incomplet"); d.PourquoiNon = "index absent"; return e; }
                if (e.Mdat.Count == 0) { d.Abimes.Add("données du son (mdat) absentes"); d.PourquoiNon = "son absent"; return e; }
                // tables de position des blocs de son (et leurs tailles, pour contrôler)
                void Parcourir(long debut, long fin, int prof)
                {
                    if (prof > 8) return;
                    var enfants = Atomes(l, debut, fin, out _, out string er2);
                    if (er2 != null) { d.Abimes.Add("index du son (moov) abîmé"); d.PourquoiNon = "index abîmé"; }
                    var stbl = enfants.FirstOrDefault(x => x.Type == "stco" || x.Type == "co64");
                    if (stbl != null)
                    {
                        var t = new Table { Pos = stbl.Pos + stbl.Entete, Co64 = stbl.Type == "co64" };
                        var c = l.Lire(t.Pos + 4, 4); long n = U32be(c, 0);
                        var data = l.Lire(t.Pos + 8, n * (t.Co64 ? 8 : 4));
                        if (data.Length != n * (t.Co64 ? 8 : 4)) { d.Abimes.Add("table des positions du son tronquée"); d.PourquoiNon = "index abîmé"; return; }
                        t.Offsets = new long[n];
                        for (int i = 0; i < n; i++) t.Offsets[i] = t.Co64 ? (long)U64be(data, i * 8) : U32be(data, i * 4);
                        t.TaillesBlocs = TaillesBlocs(l, enfants, (int)n);
                        e.Tables.Add(t);
                    }
                    foreach (var a in enfants.Where(x => x.Type == "trak" || x.Type == "mdia" || x.Type == "minf" || x.Type == "stbl"))
                        Parcourir(a.Pos + a.Entete, a.Pos + a.Taille, prof + 1);
                }
                Parcourir(moov.Pos + moov.Entete, Math.Min(moov.Pos + moov.Taille, l.Taille), 0);
                bool Dedans(long o, long taille, long dec) => e.Mdat.Any(m => o + dec >= m.Item1 && o + dec + taille <= m.Item2);
                bool Tous(long dec) => e.Tables.All(t => t.Offsets.Select((o, i) => Dedans(o, t.TaillesBlocs?[i] ?? 0, dec)).All(x => x));
                if (e.Tables.Count > 0 && !Tous(0))
                {
                    // décalage unique qui remet chaque bloc dans les données ?
                    long min = e.Tables.SelectMany(t => t.Offsets).Min();
                    var candidats = e.Mdat.Select(m => m.Item1 - min).Distinct().ToList();
                    var bon = candidats.Where(c => e.Tables.All(t => t.TaillesBlocs != null) && Tous(c)).ToList();
                    if (bon.Count == 1)
                    {
                        e.Decalage = bon[0];
                        d.Problemes.Add($"positions du son décalées de {e.Decalage} octets (index pas mis à jour par un logiciel de tags)");
                    }
                    else { d.Abimes.Add("positions du son hors des données"); d.PourquoiNon = "décalage introuvable"; }
                }
                if (d.Problemes.Count > 0 && d.PourquoiNon == null && top.Any(x => x.Type == "moof"))
                    d.PourquoiNon = "fichier fragmenté : les positions du son seraient faussées";
                if (arret < l.Taille && top.Last().Type == "mdat" && e.Tables.Any(t => t.TaillesBlocs == null) && ResteInconnu(l, arret)) SonDouteux(d, l.Taille - arret);
                if (d.Problemes.Count > 0 && d.PourquoiNon == null) d.Reparable = true;
            }
            return e;
        }

        /// <summary>Taille de chaque bloc de son (stsc + stsz). null si les tables manquent.</summary>
        static long[] TaillesBlocs(Lecteur l, List<Atome> stbl, int n)
        {
            try
            {
                var stsc = stbl.FirstOrDefault(x => x.Type == "stsc"); var stsz = stbl.FirstOrDefault(x => x.Type == "stsz");
                if (stsc == null || stsz == null) return null;
                var a = l.Lire(stsc.Pos + stsc.Entete, stsc.Taille - stsc.Entete); int ns = (int)U32be(a, 4);
                var z = l.Lire(stsz.Pos + stsz.Entete, stsz.Taille - stsz.Entete); long tailleFixe = U32be(z, 4); long nech = U32be(z, 8);
                var r = new long[n]; long ech = 0;
                for (int i = 0; i < ns; i++)
                {
                    long premier = U32be(a, 8 + i * 12) - 1, parBloc = U32be(a, 12 + i * 12);
                    long suivant = i + 1 < ns ? U32be(a, 8 + (i + 1) * 12) - 1 : n;
                    for (long b = premier; b < suivant && b < n; b++)
                    {
                        long t = 0;
                        for (long k = 0; k < parBloc && ech < nech; k++, ech++) t += tailleFixe != 0 ? tailleFixe : U32be(z, 12 + (int)ech * 4);
                        r[b] = t;
                    }
                }
                return r;
            }
            catch { return null; }
        }

        public static void Reparer(string source, string sortie)
        {
            var e = Lire(source);
            if (e.D.Problemes.Count == 0) throw new IOException("rien à réparer");
            if (!e.D.Reparable) throw new IOException("non réparable : " + e.D.PourquoiNon);
            long retire = e.Debut; // octets retirés devant : les positions absolues reculent d'autant
            using (var l = new Lecteur(source))
            using (var o = new FileStream(sortie, FileMode.CreateNew, FileAccess.Write))
                l.Copier(e.Debut, e.Fin, o);
            long dec = e.Decalage - retire;
            if (dec != 0)
                using (var f = new FileStream(sortie, FileMode.Open, FileAccess.ReadWrite))
                    foreach (var t in e.Tables)
                    {
                        int w = t.Co64 ? 8 : 4; var b = new byte[t.Offsets.Length * w];
                        for (int i = 0; i < t.Offsets.Length; i++)
                        {
                            long v = t.Offsets[i] + dec;
                            if (v < 0 || (!t.Co64 && v > uint.MaxValue)) throw new IOException("position hors limites");
                            if (t.Co64) W64be(b, i * 8, (ulong)v); else W32be(b, i * 4, (uint)v);
                        }
                        f.Position = t.Pos + 8 - retire; f.Write(b, 0, b.Length);
                    }
            ReporterChamps(e.Id3, sortie);
        }
    }
}
