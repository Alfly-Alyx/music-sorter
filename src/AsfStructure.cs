using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static RangeurMusique.Structure;

namespace RangeurMusique
{
    /// <summary>
    /// WMA (ASF) : taille ou nombre d'objets de l'en-tête faux, taille de l'objet de données fausse, octets étrangers après
    /// les données ou l'index. Réparation : valeurs corrigées, octets étrangers retirés. Vérification : paquets de son identiques.
    /// </summary>
    public static class AsfStructure
    {
        static readonly byte[] GuidEntete = { 0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C };
        static readonly byte[] GuidDonnees = { 0x36, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C };
        static bool Guid(byte[] b, int p, byte[] g) { if (p + 16 > b.Length) return false; for (int i = 0; i < 16; i++) if (b[p + i] != g[i]) return false; return true; }
        static bool GuidPlausible(byte[] b, int p) => p + 24 <= b.Length && !b.Skip(p).Take(16).All(x => x == 0);

        class Etat
        {
            public Diag D = new Diag();
            public long TailleEntete; public int NbObjets; public bool CorrigerEntete;
            public long DebutDonnees, FinDonnees; public bool CorrigerDonnees;
            public long Fin;                       // fin des objets valides (index compris)
        }

        public static Diag Analyser(string chemin) => Lire(chemin).D;

        static Etat Lire(string chemin)
        {
            var e = new Etat(); var d = e.D;
            using (var l = new Lecteur(chemin))
            {
                var h = l.Lire(0, 30);
                if (!Guid(h, 0, GuidEntete)) { d.Abimes.Add("en-tête WMA absent"); d.PourquoiNon = "pas un fichier WMA lisible"; return e; }
                long annonce = (long)U64le(h, 16); int nbAnnonce = (int)U32le(h, 24);
                // objets de l'en-tête, jusqu'à l'objet de données
                long p = 30; int nb = 0;
                while (p + 24 <= l.Taille)
                {
                    var o = l.Lire(p, 24);
                    if (Guid(o, 0, GuidDonnees)) break;
                    long t = (long)U64le(o, 16);
                    if (!GuidPlausible(o, 0) || t < 24 || p + t > l.Taille) { d.Abimes.Add("en-tête WMA illisible"); d.PourquoiNon = "en-tête illisible"; return e; }
                    p += t; nb++;
                    if (nb > 1000) { d.PourquoiNon = "en-tête illisible"; return e; }
                }
                e.TailleEntete = p; e.NbObjets = nb;
                if (annonce != p) { d.Problemes.Add($"taille de l'en-tête fausse ({annonce} au lieu de {p})"); e.CorrigerEntete = true; }
                if (nbAnnonce != nb) { d.Problemes.Add($"nombre d'objets de l'en-tête faux ({nbAnnonce} au lieu de {nb})"); e.CorrigerEntete = true; }
                var dh = l.Lire(p, 50);
                if (!Guid(dh, 0, GuidDonnees)) { d.Abimes.Add("données du son absentes"); d.PourquoiNon = "son absent"; return e; }
                long tailleDonnees = (long)U64le(dh, 16);
                e.DebutDonnees = p;
                // fin réelle des données : début du premier objet d'index qui suit, sinon fin du fichier
                long finReelle = l.Taille;
                if (tailleDonnees >= 50 && p + tailleDonnees <= l.Taille)
                {
                    finReelle = p + tailleDonnees;
                }
                else if (tailleDonnees == 0 || p + tailleDonnees > l.Taille)
                {
                    if (tailleDonnees != 0) { d.Abimes.Add("son coupé : le fichier est incomplet"); e.CorrigerDonnees = true; d.Problemes.Add("taille des données plus grande que le fichier"); }
                }
                else { d.Abimes.Add("taille des données impossible"); d.PourquoiNon = "données illisibles"; return e; }
                e.FinDonnees = finReelle;
                d.Son.Add((p + 50, finReelle));
                // objets après les données (index)
                long q = finReelle;
                while (q + 24 <= l.Taille)
                {
                    var o = l.Lire(q, 24); long t = (long)U64le(o, 16);
                    if (!GuidPlausible(o, 0) || t < 24 || q + t > l.Taille) break;
                    q += t;
                }
                e.Fin = q;
                if (q < l.Taille)
                {
                    var reste = l.Lire(q, l.Taille - q);
                    // aucun index entre les données et ces octets : la taille des données annoncée est peut-être trop petite
                    if (q == finReelle && ResteInconnu(l, q)) SonDouteux(d, l.Taille - q);
                    if (!QueDesZeros(reste)) d.Problemes.Add($"{l.Taille - q} octets étrangers à la fin");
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
            {
                var h = l.Lire(0, 30);
                W64le(h, 16, (ulong)e.TailleEntete); W32le(h, 24, (uint)e.NbObjets);
                o.Write(h, 0, 30);
                l.Copier(30, e.DebutDonnees, o);
                var dh = l.Lire(e.DebutDonnees, 50);
                W64le(dh, 16, (ulong)(e.FinDonnees - e.DebutDonnees));
                o.Write(dh, 0, 50);
                l.Copier(e.DebutDonnees + 50, e.Fin, o);
            }
        }
    }
}
