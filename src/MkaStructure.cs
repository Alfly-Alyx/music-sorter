using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static RangeurMusique.Structure;

namespace RangeurMusique
{
    /// <summary>
    /// MKA (Matroska audio) : en-tête EBML, segment plus long que le fichier (fichier incomplet), octets étrangers ou tags
    /// ID3/APE ajoutés après le segment. Réparation : fin nettoyée. Vérification : segment identique.
    /// </summary>
    public static class MkaStructure
    {
        static long Vint(byte[] b, int p, out int longueur, bool garderMarque = false)
        {
            longueur = 0; if (p >= b.Length) return -1;
            int premier = b[p]; int n = 1; int masque = 0x80;
            while (n <= 8 && (premier & masque) == 0) { n++; masque >>= 1; }
            if (n > 8 || p + n > b.Length) return -1;
            long v = garderMarque ? premier : premier & (masque - 1);
            bool inconnu = (premier & (masque - 1)) == masque - 1;
            for (int i = 1; i < n; i++) { v = (v << 8) | b[p + i]; if (b[p + i] != 0xFF) inconnu = false; }
            longueur = n;
            return !garderMarque && inconnu ? long.MaxValue : v;
        }

        class Etat { public Diag D = new Diag(); public long FinSegment; }

        public static Diag Analyser(string chemin) => Lire(chemin).D;

        static Etat Lire(string chemin)
        {
            var e = new Etat(); var d = e.D;
            using (var l = new Lecteur(chemin))
            {
                var b = l.Lire(0, 64);
                if (!(b.Length > 4 && b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3)) { d.Abimes.Add("en-tête Matroska absent"); d.PourquoiNon = "en-tête illisible"; return e; }
                long th = Vint(b, 4, out int n1); if (th < 0) { d.PourquoiNon = "en-tête illisible"; return e; }
                long ps = 4 + n1 + th;
                var s = l.Lire(ps, 16);
                if (!(s.Length > 5 && s[0] == 0x18 && s[1] == 0x53 && s[2] == 0x80 && s[3] == 0x67)) { d.Abimes.Add("segment Matroska absent"); d.PourquoiNon = "segment absent"; return e; }
                long ts = Vint(s, 4, out int n2);
                long debut = ps + 4 + n2;
                if (ts == long.MaxValue) { e.FinSegment = l.Taille; d.Son.Add((debut, l.Taille)); return e; } // taille inconnue (enregistrement en direct) : jusqu'à la fin
                e.FinSegment = debut + ts;
                if (e.FinSegment > l.Taille) { d.Abimes.Add("son coupé : fichier incomplet"); d.PourquoiNon = "fichier incomplet"; d.Son.Add((debut, l.Taille)); return e; }
                d.Son.Add((debut, e.FinSegment));
                if (e.FinSegment < l.Taille)
                {
                    var tags = new List<TagZone>(); var dd = new Diag();
                    LireTagsFin(l, e.FinSegment, tags, dd);
                    if (ResteInconnu(l, e.FinSegment)) SonDouteux(d, l.Taille - e.FinSegment);
                    if (tags.Count > 0) d.Problemes.Add("tag " + tags[0].Sorte + " ajouté après le fichier Matroska (non standard)");
                    else if (!QueDesZeros(l.Lire(e.FinSegment, l.Taille - e.FinSegment))) d.Problemes.Add($"{l.Taille - e.FinSegment} octets étrangers à la fin");
                }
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
                l.Copier(0, e.FinSegment, o);
        }
    }
}
