using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static RangeurMusique.Structure;

namespace RangeurMusique
{
    /// <summary>
    /// WAV (RIFF) et AIFF (FORM) : taille globale fausse, bloc de son annoncé plus long que le fichier, octet de bourrage manquant,
    /// blocs illisibles ou octets étrangers après les blocs, blocs de tags ID3 en double (AIFF).
    /// Réparation : fichier réécrit avec les blocs valides et les bonnes tailles. Vérification : échantillons identiques.
    /// </summary>
    public static class RiffStructure
    {
        class Bloc { public string Id; public long Pos, Taille, Dispo; }

        class Etat
        {
            public Diag D = new Diag();
            public bool Aiff, Rf64;
            public string Forme;           // WAVE, AIFF, AIFC
            public List<Bloc> Blocs = new List<Bloc>();
        }

        public static Diag AnalyserWav(string chemin) => Lire(chemin, false).D;
        public static Diag AnalyserAiff(string chemin) => Lire(chemin, true).D;

        static readonly string[] Connus = { "data", "fmt ", "LIST", "id3 ", "ID3 ", "SSND", "COMM", "bext", "fact", "cue ", "JUNK", "junk", "PAD ", "smpl", "inst", "acid", "FVER", "MARK", "NAME", "AUTH", "ANNO", "(c) ", "APPL", "COMT", "PEAK", "iXML", "_PMX", "DISP", "LGWV", "ResU", "cart", "levl", "afsp", "MEXT", "olym" };
        static bool Connu(byte[] b, int p) => p + 4 <= b.Length && Connus.Contains(System.Text.Encoding.ASCII.GetString(b, p, 4));
        static bool IdValide(byte[] b, int p) => p + 4 <= b.Length && Enumerable.Range(p, 4).All(i => b[i] >= 32 && b[i] < 127);

        static Etat Lire(string chemin, bool aiff)
        {
            var e = new Etat { Aiff = aiff }; var d = e.D;
            using (var l = new Lecteur(chemin))
            {
                var h = l.Lire(0, 12);
                uint U(byte[] b, int p) => aiff ? U32be(b, p) : U32le(b, p);
                if (aiff ? !(Ascii(h, 0, "FORM") && (Ascii(h, 8, "AIFF") || Ascii(h, 8, "AIFC"))) : !((Ascii(h, 0, "RIFF") || Ascii(h, 0, "RF64")) && Ascii(h, 8, "WAVE")))
                { d.Abimes.Add(aiff ? "en-tête AIFF absent" : "en-tête WAV absent"); d.PourquoiNon = "en-tête illisible"; return e; }
                e.Rf64 = Ascii(h, 0, "RF64"); e.Forme = System.Text.Encoding.ASCII.GetString(h, 8, 4);
                long annonce = U(h, 4) + 8L;
                string son = aiff ? "SSND" : "data", format = aiff ? "COMM" : "fmt ";
                long p = 12, perdu = -1; // perdu : début des octets qui ne seraient pas recopiés
                while (p + 8 <= l.Taille)
                {
                    var c = l.Lire(p, 8);
                    var prec0 = e.Blocs.LastOrDefault();
                    if (prec0 != null && prec0.Taille % 2 == 1 && !Connu(c, 0) && Connu(l.Lire(p - 1, 4), 0))
                    { d.Problemes.Add($"octet de bourrage manquant après le bloc « {prec0.Id.Trim()} »"); p -= 1; continue; }
                    if (!IdValide(c, 0))
                    {
                        // bourrage manquant : le bloc suivant commence un octet plus tôt
                        var prec = e.Blocs.LastOrDefault();
                        if (prec != null && prec.Taille % 2 == 1 && IdValide(l.Lire(p - 1, 4), 0))
                        { d.Problemes.Add($"octet de bourrage manquant après le bloc « {prec.Id.Trim()} »"); p -= 1; continue; }
                        break;
                    }
                    var id = System.Text.Encoding.ASCII.GetString(c, 0, 4);
                    long t = U(c, 4);
                    if (e.Rf64 && (id == "data" || id == "ds64") && t == 0xFFFFFFFF) { d.Son.Add((p + 8, l.Taille)); e.Blocs.Add(new Bloc { Id = id, Pos = p, Taille = l.Taille - p - 8, Dispo = l.Taille - p - 8 }); break; }
                    long dispo = Math.Min(t, l.Taille - p - 8);
                    e.Blocs.Add(new Bloc { Id = id, Pos = p, Taille = t, Dispo = dispo });
                    if (p + 8 + t > l.Taille)
                    {
                        if (id == son) { d.Abimes.Add("son coupé : le fichier est plus court que ce qu'il annonce"); d.Problemes.Add("taille du son plus grande que le fichier"); }
                        else { d.Problemes.Add($"bloc « {id.Trim()} » plus long que le fichier"); e.Blocs.RemoveAt(e.Blocs.Count - 1); perdu = p; }
                        p = l.Taille; break;
                    }
                    p += 8 + t + (t & 1);
                }
                if (p < l.Taille)
                {
                    perdu = p;
                    var reste = l.Lire(Math.Min(p, l.Taille), l.Taille - p);
                    if (!QueDesZeros(reste)) d.Problemes.Add($"{l.Taille - p} octets illisibles après les blocs");
                }
                // rien de connu entre le son et ces octets : la taille du son annoncée est peut-être trop petite (ou nulle)
                if (perdu >= 0 && e.Blocs.LastOrDefault(b => b.Id == son || Connus.Contains(b.Id))?.Id == son && ResteInconnu(l, perdu)) SonDouteux(d, l.Taille - perdu);
                if (!e.Blocs.Any(b => b.Id == format)) { d.Abimes.Add($"bloc « {format.Trim()} » absent"); d.PourquoiNon = "format du son inconnu"; }
                var bs = e.Blocs.FirstOrDefault(b => b.Id == son);
                if (bs == null) { d.Abimes.Add("bloc de son absent"); d.PourquoiNon = "son absent"; }
                else if (d.Son.Count == 0)
                {
                    // son coupé : on ne garde qu'un nombre entier d'échantillons
                    var fmt = e.Blocs.FirstOrDefault(x => x.Id == "fmt ");
                    if (!aiff && fmt != null && bs.Dispo < bs.Taille && fmt.Dispo >= 14) { int align = BitConverter.ToUInt16(l.Lire(fmt.Pos + 8 + 12, 2), 0); if (align > 0) bs.Dispo -= bs.Dispo % align; }
                    foreach (var b in e.Blocs.Where(x => x.Id == son)) d.Son.Add((b.Pos + 8, b.Pos + 8 + b.Dispo));
                }
                if (aiff)
                {
                    var id3 = e.Blocs.Where(b => b.Id == "ID3 " || b.Id == "id3 ").ToList();
                    if (id3.Count > 1) d.Problemes.Add($"{id3.Count} blocs de tags ID3 (les logiciels n'en lisent qu'un)");
                }
                long reel = Math.Min(l.Taille, p);
                if (!e.Rf64 && annonce != reel && !d.Problemes.Any(x => x.Contains("plus grande que le fichier")))
                    d.Problemes.Add($"taille globale fausse ({annonce} au lieu de {reel})");
                if (d.Problemes.Count > 0 && d.PourquoiNon == null && !e.Rf64) d.Reparable = true;
                if (e.Rf64 && d.Problemes.Count > 0 && d.PourquoiNon == null) d.PourquoiNon = "fichier RF64 (plus de 4 Go) : réparation non prise en charge";
            }
            return e;
        }

        public static void ReparerWav(string source, string sortie) => Reparer(source, sortie, false);
        public static void ReparerAiff(string source, string sortie) => Reparer(source, sortie, true);

        static void Reparer(string source, string sortie, bool aiff)
        {
            var e = Lire(source, aiff);
            if (e.D.Problemes.Count == 0) throw new IOException("rien à réparer");
            if (!e.D.Reparable) throw new IOException("non réparable : " + e.D.PourquoiNon);
            var blocs = e.Blocs.ToList();
            if (aiff)
            {
                // un seul bloc ID3 : le dernier (celui que lisent les logiciels), complété par les champs des autres
                var id3 = blocs.Where(b => b.Id == "ID3 " || b.Id == "id3 ").ToList();
                foreach (var b in id3.Take(id3.Count - 1)) blocs.Remove(b);
            }
            using (var l = new Lecteur(source))
            using (var o = new FileStream(sortie, FileMode.CreateNew, FileAccess.Write))
            {
                void W(uint v) { var b = new byte[4]; if (aiff) W32be(b, 0, v); else W32le(b, 0, v); o.Write(b, 0, 4); }
                o.Write(System.Text.Encoding.ASCII.GetBytes(aiff ? "FORM" : "RIFF"), 0, 4); W(0);
                o.Write(System.Text.Encoding.ASCII.GetBytes(e.Forme), 0, 4);
                foreach (var b in blocs)
                {
                    long t = b.Dispo;
                    o.Write(System.Text.Encoding.ASCII.GetBytes(b.Id), 0, 4); W((uint)t);
                    if (aiff && (b.Id == "ID3 " || b.Id == "id3 "))
                    {
                        var tags = e.Blocs.Where(x => x.Id == "ID3 " || x.Id == "id3 ").Select(x => new TagZone { Octets = l.Lire(x.Pos + 8, x.Dispo) }).Reverse().ToList();
                        var f = FusionId3(tags);
                        o.Position -= 4; W((uint)f.Length); o.Write(f, 0, f.Length); t = f.Length;
                    }
                    else l.Copier(b.Pos + 8, b.Pos + 8 + t, o);
                    if ((t & 1) == 1) o.WriteByte(0);
                }
                long total = o.Length;
                o.Position = 4; W((uint)(total - 8));
            }
        }
    }
}
