using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static RangeurMusique.Structure;

namespace RangeurMusique
{
    /// <summary>
    /// DSD : DSF (Sony) et DFF (DSDIFF, Philips). Défauts : taille totale fausse, pointeur vers les tags faux, tags ID3 en double,
    /// octets étrangers après les blocs. Réparation : tailles et pointeur corrigés, un seul tag ID3. Vérification : données DSD identiques.
    /// </summary>
    public static class DsdStructure
    {
        // ---------------- DSF ----------------
        class EtatDsf { public Diag D = new Diag(); public long FinDonnees; public List<TagZone> Id3 = new List<TagZone>(); }

        public static Diag AnalyserDsf(string chemin) => LireDsf(chemin).D;

        static EtatDsf LireDsf(string chemin)
        {
            var e = new EtatDsf(); var d = e.D;
            using (var l = new Lecteur(chemin))
            {
                var h = l.Lire(0, 92);
                if (h.Length < 92 || !Ascii(h, 0, "DSD ") || !Ascii(h, 28, "fmt ")) { d.Abimes.Add("en-tête DSF absent"); d.PourquoiNon = "en-tête illisible"; return e; }
                long total = (long)U64le(h, 12), meta = (long)U64le(h, 20), tfmt = (long)U64le(h, 32);
                long pd = 28 + tfmt; var dh = l.Lire(pd, 12);
                if (!Ascii(dh, 0, "data")) { d.Abimes.Add("bloc de son absent"); d.PourquoiNon = "son absent"; return e; }
                long td = (long)U64le(dh, 4);
                e.FinDonnees = pd + td;
                if (e.FinDonnees > l.Taille) { d.Abimes.Add("son coupé : fichier incomplet"); d.PourquoiNon = "fichier incomplet"; d.Son.Add((pd + 12, l.Taille)); return e; }
                d.Son.Add((pd + 12, e.FinDonnees));
                // tags ID3 après les données (un ou plusieurs)
                long p = e.FinDonnees;
                while (p + 10 <= l.Taille)
                {
                    var t = l.Lire(p, 10);
                    if (!Ascii(t, 0, "ID3")) break;
                    long n = (t[6] << 21) | (t[7] << 14) | (t[8] << 7) | t[9]; long fin = p + 10 + n + ((t[5] & 0x10) != 0 ? 10 : 0);
                    if (fin > l.Taille) break;
                    e.Id3.Add(new TagZone { Debut = p, Fin = fin, Octets = l.Lire(p, fin - p) }); p = fin;
                }
                if (e.Id3.Count > 1) d.Problemes.Add($"{e.Id3.Count} tags ID3 empilés (les logiciels n'en lisent qu'un)");
                if (p < l.Taille && !QueDesZeros(l.Lire(p, l.Taille - p))) d.Problemes.Add($"{l.Taille - p} octets étrangers à la fin");
                if (p == e.FinDonnees && p < l.Taille && ResteInconnu(l, p)) SonDouteux(d, l.Taille - p);
                long attenduMeta = e.Id3.Count > 0 ? e.FinDonnees : 0;
                if (meta != attenduMeta && !(meta == 0 && e.Id3.Count == 0)) d.Problemes.Add("position des tags annoncée fausse");
                long attenduTotal = e.Id3.Count > 0 ? e.Id3.Last().Fin : e.FinDonnees;
                if (total != attenduTotal && total != l.Taille) d.Problemes.Add($"taille totale annoncée fausse ({total} au lieu de {attenduTotal})");
                if (d.Problemes.Count > 0 && d.PourquoiNon == null) d.Reparable = true;
            }
            return e;
        }

        public static void ReparerDsf(string source, string sortie)
        {
            var e = LireDsf(source);
            if (e.D.Problemes.Count == 0) throw new IOException("rien à réparer");
            if (!e.D.Reparable) throw new IOException("non réparable : " + e.D.PourquoiNon);
            // le tag lu par les logiciels est celui que pointe l'en-tête, c.-à-d. le premier : il est complété par les autres
            var id3 = FusionId3(e.Id3);
            using (var l = new Lecteur(source))
            using (var o = new FileStream(sortie, FileMode.CreateNew, FileAccess.Write))
            {
                var h = l.Lire(0, 28);
                W64le(h, 12, (ulong)(e.FinDonnees + id3.Length));
                W64le(h, 20, (ulong)(id3.Length > 0 ? e.FinDonnees : 0));
                o.Write(h, 0, 28);
                l.Copier(28, e.FinDonnees, o);
                o.Write(id3, 0, id3.Length);
            }
        }

        // ---------------- DFF ----------------
        class Morceau { public string Id; public long Pos, Taille; }
        class EtatDff { public Diag D = new Diag(); public List<Morceau> Blocs = new List<Morceau>(), Dehors = new List<Morceau>(); public long FinBlocs; }

        public static Diag AnalyserDff(string chemin) => LireDff(chemin).D;

        static EtatDff LireDff(string chemin)
        {
            var e = new EtatDff(); var d = e.D;
            using (var l = new Lecteur(chemin))
            {
                var h = l.Lire(0, 16);
                if (h.Length < 16 || !Ascii(h, 0, "FRM8") || !Ascii(h, 12, "DSD ")) { d.Abimes.Add("en-tête DFF absent"); d.PourquoiNon = "en-tête illisible"; return e; }
                long annonce = (long)U64be(h, 4) + 12;
                long p = 16;
                while (p + 12 <= l.Taille)
                {
                    var c = l.Lire(p, 12);
                    if (!Enumerable.Range(0, 4).All(i => c[i] >= 32 && c[i] < 127)) break;
                    long t = (long)U64be(c, 4);
                    var m = new Morceau { Id = System.Text.Encoding.ASCII.GetString(c, 0, 4), Pos = p, Taille = t };
                    if (t < 0 || t > l.Taille - p - 12) // taille impossible comprise
                    {
                        if (m.Id == "DSD " || m.Id == "DST ") { d.Abimes.Add("son coupé : fichier incomplet"); d.PourquoiNon = "fichier incomplet"; }
                        break;
                    }
                    (p < annonce ? e.Blocs : e.Dehors).Add(m);
                    p += 12 + t + (t & 1);
                }
                e.FinBlocs = Math.Min(p, l.Taille);
                var son = e.Blocs.Concat(e.Dehors).FirstOrDefault(b => b.Id == "DSD " || b.Id == "DST ");
                if (son == null) { d.Abimes.Add("bloc de son absent"); d.PourquoiNon = d.PourquoiNon ?? "son absent"; return e; }
                d.Son.Add((son.Pos + 12, son.Pos + 12 + son.Taille));
                if (e.Dehors.Count > 0) d.Problemes.Add("bloc(s) " + string.Join(", ", e.Dehors.Select(x => "« " + x.Id.Trim() + " »")) + " placé(s) hors du fichier (taille FRM8 trop petite)");
                else if (annonce != e.FinBlocs) d.Problemes.Add($"taille totale annoncée fausse ({annonce} au lieu de {e.FinBlocs})");
                var id3 = e.Blocs.Concat(e.Dehors).Count(b => b.Id == "ID3 ");
                if (id3 > 1) d.Problemes.Add($"{id3} blocs de tags ID3 (les logiciels n'en lisent qu'un)");
                if (e.FinBlocs < l.Taille && !QueDesZeros(l.Lire(e.FinBlocs, l.Taille - e.FinBlocs))) d.Problemes.Add($"{l.Taille - e.FinBlocs} octets étrangers à la fin");
                if (e.FinBlocs < l.Taille && e.Blocs.Concat(e.Dehors).Last() == son && ResteInconnu(l, e.FinBlocs)) SonDouteux(d, l.Taille - e.FinBlocs);
                if (d.Problemes.Count > 0 && d.PourquoiNon == null) d.Reparable = true;
            }
            return e;
        }

        public static void ReparerDff(string source, string sortie)
        {
            var e = LireDff(source);
            if (e.D.Problemes.Count == 0) throw new IOException("rien à réparer");
            if (!e.D.Reparable) throw new IOException("non réparable : " + e.D.PourquoiNon);
            var tous = e.Blocs.Concat(e.Dehors).ToList();
            var id3 = tous.Where(b => b.Id == "ID3 ").ToList();
            using (var l = new Lecteur(source))
            using (var o = new FileStream(sortie, FileMode.CreateNew, FileAccess.Write))
            {
                o.Write(l.Lire(0, 16), 0, 16);
                foreach (var b in tous.Where(b => b.Id != "ID3 "))
                {
                    l.Copier(b.Pos, b.Pos + 12 + b.Taille, o);
                    if ((b.Taille & 1) == 1) o.WriteByte(0);
                }
                if (id3.Count > 0)
                {
                    var f = FusionId3(id3.AsEnumerable().Reverse().Select(b => new TagZone { Octets = l.Lire(b.Pos + 12, b.Taille) }).ToList());
                    var h = new byte[12]; System.Text.Encoding.ASCII.GetBytes("ID3 ").CopyTo(h, 0); W64be(h, 4, (ulong)f.Length);
                    o.Write(h, 0, 12); o.Write(f, 0, f.Length); if ((f.Length & 1) == 1) o.WriteByte(0);
                }
                var t = new byte[8]; W64be(t, 0, (ulong)(o.Length - 12)); o.Position = 4; o.Write(t, 0, 8);
            }
        }
    }
}
