using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace RangeurMusique
{
    /// <summary>Retrouve l'album d'un morceau sur MusicBrainz (base libre, sans compte). Lecture seule : rien n'est écrit dans les fichiers.</summary>
    public class RechercheAlbum
    {
        public class Resultat { public string Album; public string Annee; public string Type; }

        readonly string fichierCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RangeurMusique", "albums-trouves.tsv");
        readonly Dictionary<string, Resultat> cache = new Dictionary<string, Resultat>();
        DateTime derniere = DateTime.MinValue;
        public int Requetes, Erreurs;
        public string DerniereErreur;

        public RechercheAlbum()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            try
            {
                if (File.Exists(fichierCache))
                    foreach (var l in File.ReadAllLines(fichierCache, Encoding.UTF8))
                    {
                        var c = l.Split('\t');
                        if (c.Length >= 4) cache[c[0]] = c[1].Length == 0 ? null : new Resultat { Album = c[1], Annee = c[2], Type = c[3] };
                    }
            }
            catch { }
        }

        static readonly Regex RxBruit = new Regex(@"\s*[\(\[](official|officiel|lyrics?|paroles|audio|video|vid[ée]o|clip|hd|hq|4k|visualizer|music video|explicit|remaster[^\)\]]*|live[^\)\]]*|bass cover|cover)[^\)\]]*[\)\]]", RegexOptions.IgnoreCase);

        /// <summary>Titre nettoyé pour la recherche (« Adele - Hello (Official Music Video) » → « Hello »).</summary>
        public static string TitrePropre(string titre, string artiste)
        {
            if (string.IsNullOrWhiteSpace(titre)) return null;
            var t = titre.Trim().Trim('\'', '"', '‘', '’', '“', '”').Trim();
            t = RxBruit.Replace(t, "").Trim();
            int i = t.IndexOf(" - ", StringComparison.Ordinal);
            if (i > 0 && artiste != null && Noms.Concordent(t.Substring(0, i), artiste)) t = t.Substring(i + 3).Trim();
            t = Noms.SansFeat(t).Trim().Trim('\'', '"').Trim();
            return t.Length == 0 ? null : t;
        }

        static string Echapper(string s) => Regex.Replace(s, @"([+\-!(){}\[\]^""~*?:\\/]|&&|\|\|)", @"\$1");

        public Resultat Chercher(string artiste, string titre, CancellationToken stop)
        {
            var cle = Noms.CleArtiste(artiste) + "|" + Noms.Cle(titre);
            if (cache.TryGetValue(cle, out var deja)) return deja;
            var url = "https://musicbrainz.org/ws/2/recording?fmt=json&limit=25&query=" +
                      Uri.EscapeDataString($"recording:\"{Echapper(titre)}\" AND artist:\"{Echapper(Noms.SansFeat(artiste))}\"");
            string json = null;
            for (int essai = 0; essai < 4 && json == null; essai++)
            {
                stop.ThrowIfCancellationRequested();
                var attente = TimeSpan.FromMilliseconds(essai == 0 ? 1100 : 3000 * essai) - (DateTime.UtcNow - derniere);
                if (attente > TimeSpan.Zero) Thread.Sleep(attente); // règle MusicBrainz : 1 requête par seconde
                derniere = DateTime.UtcNow;
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.UserAgent = "MusicSorter/" + MiseAJour.VersionActuelle + " ( https://github.com/Alfly-Alyx/music-sorter )";
                    req.Accept = "application/json";
                    req.Timeout = 20000;
                    using (var rep = (HttpWebResponse)req.GetResponse())
                    using (var sr = new StreamReader(rep.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
                    Requetes++;
                }
                catch (WebException e) when (e.Response is HttpWebResponse r && ((int)r.StatusCode == 503 || (int)r.StatusCode == 429)) { DerniereErreur = "serveur occupé"; }
                catch (Exception e) { DerniereErreur = e.Message; Erreurs++; return null; } // pas de cache : on pourra réessayer
            }
            if (json == null) { Erreurs++; return null; }
            var res = Choisir(json, artiste, titre);
            cache[cle] = res;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fichierCache));
                File.AppendAllText(fichierCache, $"{cle}\t{res?.Album ?? ""}\t{res?.Annee ?? ""}\t{res?.Type ?? ""}\n", Encoding.UTF8);
            }
            catch { }
            return res;
        }

        /// <summary>Choisit l'album d'origine : enregistrement correspondant (artiste + titre), sortie officielle,
        /// de préférence un album studio (ni compilation ni live), sinon EP, sinon bande originale ; la plus ancienne.</summary>
        public static Resultat Choisir(string json, string artiste, string titre)
        {
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var racine = js.DeserializeObject(json) as Dictionary<string, object>;
            if (racine == null || !(racine.TryGetValue("recordings", out var r) && r is IEnumerable recs)) return null;
            var cleArt = Noms.CleArtiste(artiste);
            var cleTitre = Noms.Cle(titre);
            var candidats = new List<(int rang, string date, string album, string type)>();
            foreach (Dictionary<string, object> rec in recs.OfType<Dictionary<string, object>>())
            {
                int score = rec.TryGetValue("score", out var sc) ? Convert.ToInt32(sc) : 0;
                if (score < 80) continue;
                var t = Noms.Cle(Chaine(rec, "title"));
                if (t != cleTitre && !(t.StartsWith(cleTitre) && cleTitre.Length >= 4)) continue;
                var credit = string.Join(" ", Liste(rec, "artist-credit").Select(c => Chaine(c, "name")));
                var cc = Noms.Cle(credit);
                if (cleArt.Length == 0 || !(cc.Contains(cleArt) || (cc.Length >= 3 && cleArt.Contains(cc)))) continue;
                foreach (var rel in Liste(rec, "releases"))
                {
                    var statut = Chaine(rel, "status");
                    if (statut != null && statut != "Official") continue;
                    var rg = rel.TryGetValue("release-group", out var o) ? o as Dictionary<string, object> : null;
                    if (rg == null) continue;
                    var prim = Chaine(rg, "primary-type");
                    var sec = rg.TryGetValue("secondary-types", out var s2) && s2 is IEnumerable e2 ? e2.OfType<string>().ToList() : new List<string>();
                    int rang;
                    if (prim == "Album" && sec.Count == 0) rang = 0;
                    else if (prim == "EP" && sec.Count == 0) rang = 1;
                    else if (prim == "Album" && sec.Count == 1 && sec[0] == "Soundtrack") rang = 2;
                    else continue; // compilations, live, singles, remix… : pas l'album d'origine
                    // l'album doit être celui de l'artiste (pas une compilation « Various Artists »)
                    var creditRel = string.Join(" ", Liste(rel, "artist-credit").Select(c => Chaine(c, "name")));
                    if (creditRel.Length > 0 && !Noms.Cle(creditRel).Contains(cleArt) && rang != 2) continue;
                    var date = Chaine(rel, "date") ?? "9999";
                    candidats.Add((rang, date.Length == 0 ? "9999" : date, Chaine(rg, "title") ?? Chaine(rel, "title"), prim + (sec.Count > 0 ? " / " + string.Join(", ", sec) : "")));
                }
            }
            var best = candidats.Where(c => !string.IsNullOrWhiteSpace(c.album)).OrderBy(c => c.rang).ThenBy(c => c.date, StringComparer.Ordinal).FirstOrDefault();
            if (best.album == null) return null;
            return new Resultat { Album = best.album.Trim(), Annee = best.date.Length >= 4 && best.date != "9999" ? best.date.Substring(0, 4) : "", Type = best.type };
        }

        static string Chaine(Dictionary<string, object> d, string k) => d != null && d.TryGetValue(k, out var v) ? v as string : null;
        static IEnumerable<Dictionary<string, object>> Liste(Dictionary<string, object> d, string k) =>
            d != null && d.TryGetValue(k, out var v) && v is IEnumerable e ? e.OfType<Dictionary<string, object>>() : Enumerable.Empty<Dictionary<string, object>>();
    }
}
