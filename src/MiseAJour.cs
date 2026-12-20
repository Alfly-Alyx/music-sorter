using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace RangeurMusique
{
    /// <summary>
    /// Mise à jour depuis les versions publiées sur GitHub. La recherche n'envoie rien d'autre que la version du logiciel.
    /// Le fichier téléchargé n'est installé que si sa taille, son empreinte SHA-256 (donnée par GitHub) et sa version sont les bonnes.
    /// </summary>
    public static class MiseAJour
    {
        const string Depot = "Alfly-Alyx/music-sorter", NomExe = "MusicSorter.exe";
        public const string PageVersions = "https://github.com/" + Depot + "/releases/latest";

        public class Nouvelle { public Version Version; public string Notes, Url, Sha256; public long Taille; }

        public static Version VersionActuelle { get { var v = Assembly.GetExecutingAssembly().GetName().Version; return new Version(v.Major, v.Minor, v.Build); } }

        static HttpWebRequest Requete(string url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "MusicSorter/" + VersionActuelle; r.Timeout = 15000; r.ReadWriteTimeout = 30000;
            return r;
        }

        /// <summary>Dernière version publiée si elle est plus récente que « actuelle », sinon null. Exception sans Internet.</summary>
        public static Nouvelle Chercher(Version actuelle)
        {
            string json;
            var req = Requete("https://api.github.com/repos/" + Depot + "/releases/latest"); req.Accept = "application/vnd.github+json";
            using (var rep = req.GetResponse())
            using (var sr = new StreamReader(rep.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
            var d = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json);
            if (!Version.TryParse(((string)d["tag_name"]).TrimStart('v', 'V'), out var v)) return null;
            v = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            if (v <= actuelle) return null;
            var f = ((object[])d["assets"]).Cast<Dictionary<string, object>>().FirstOrDefault(x => string.Equals((string)x["name"], NomExe, StringComparison.OrdinalIgnoreCase));
            if (f == null) return null; // version publiée sans le logiciel : rien à installer
            var empreinte = f.TryGetValue("digest", out var e) ? e as string : null;
            return new Nouvelle
            {
                Version = v, Notes = ((d.TryGetValue("body", out var b) ? b as string : null) ?? "").Trim(), Url = (string)f["browser_download_url"], Taille = Convert.ToInt64(f["size"]),
                Sha256 = empreinte != null && empreinte.StartsWith("sha256:") ? empreinte.Substring(7) : null
            };
        }

        /// <summary>Télécharge, vérifie, puis remplace exe. L'ancien logiciel est gardé sous « .ancien » jusqu'au prochain lancement
        /// et remis en place si le remplacement échoue.</summary>
        public static void Installer(Nouvelle n, string exe, IProgress<string> progres)
        {
            if (n.Sha256 == null) throw new IOException("GitHub ne donne pas l'empreinte du fichier : vérification impossible");
            if (!n.Url.StartsWith("https://github.com/" + Depot + "/releases/download/", StringComparison.OrdinalIgnoreCase)) throw new IOException("adresse de téléchargement inattendue");
            string nouveau = exe + ".nouveau", ancien = exe + ".ancien";
            try
            {
                using (var h = SHA256.Create())
                {
                    long lu = 0;
                    using (var rep = Requete(n.Url).GetResponse())
                    using (var s = rep.GetResponseStream())
                    using (var o = new FileStream(nouveau, FileMode.Create, FileAccess.Write))
                    {
                        var buf = new byte[1 << 16]; int r;
                        while ((r = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            lu += r; if (lu > n.Taille) break;
                            o.Write(buf, 0, r); h.TransformBlock(buf, 0, r, null, 0);
                            progres?.Report($"Téléchargement de la mise à jour : {lu * 100 / Math.Max(1, n.Taille)} %");
                        }
                        h.TransformFinalBlock(new byte[0], 0, 0);
                    }
                    if (lu != n.Taille || !string.Equals(BitConverter.ToString(h.Hash).Replace("-", ""), n.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("le fichier téléchargé est incomplet ou modifié");
                }
                var va = AssemblyName.GetAssemblyName(nouveau).Version;
                if (va.Major != n.Version.Major || va.Minor != n.Version.Minor || va.Build != n.Version.Build) throw new IOException($"le fichier publié est la version {va}, pas la {n.Version}");
                if (File.Exists(ancien)) File.Delete(ancien);
                File.Move(exe, ancien); // Windows permet de renommer un logiciel en cours d'utilisation
                try { File.Move(nouveau, exe); } catch { File.Move(ancien, exe); throw; }
            }
            catch { try { File.Delete(nouveau); } catch { } throw; }
        }

        /// <summary>Après une mise à jour : efface l'ancien logiciel dès qu'il est fermé.</summary>
        public static void Nettoyer()
        {
            var ancien = Assembly.GetExecutingAssembly().Location + ".ancien";
            if (!File.Exists(ancien)) return;
            Task.Run(() => { for (int i = 0; i < 20; i++) { try { File.Delete(ancien); return; } catch { Thread.Sleep(1000); } } });
        }
    }
}
