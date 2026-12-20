using System;
using System.Collections.Generic;
using System.Linq;

namespace RangeurMusique
{
    public class Fichier
    {
        public string Chemin;        // chemin complet
        public string Rel;           // relatif à la bibliothèque
        public string DossierRel;    // dossier relatif ("" = racine)
        public string Nom;           // nom du fichier avec extension
        public string Ext;
        public long Taille;
        public DateTime Modif;
        public bool EstAudio;

        // Tags (lecture seule)
        public string TagArtiste, TagArtisteAlbum, TagAlbum, TagTitre;
        public int TagPiste, TagDisque, TagAnnee;
        public bool TagCompil;
        public string ErreurTag;
        public string[] TagPerformersBruts, TagAlbumArtistsBruts; // valeurs exactes, pour la correction des majuscules
        public string TagAlbumBrut, TagTitreBrut;     // titre brut : null si le fichier a plusieurs titres (jamais réécrit)
        public bool TagsRiffInfo;    // WAV à tags RIFF INFO seulement : lus, jamais réécrits par TagLib
        public bool TagsMkaBruts;    // MKA dont les tags sans niveau (ffmpeg) sont relus à la main : jamais réécrits par TagLib
        public string WavAReparer;   // WAV : ce que la réparation des tags changerait (null = rien)
        public string StructProbleme;  // défauts de structure réparables trouvés (null = sain)
        public bool StructReparable;
        public string StructAbime;     // son abîmé ou défaut non réparable (signalé seulement)
        public bool WavPcm, SonDouteux;          // WAV PCM 16/24 bits (convertible en FLAC)

        // Nom de fichier
        public int NomPiste;
        public string NomArtiste, NomTitre;

        // Calculé
        public int Disque;           // disque retenu (tag, repère dans l'album, ou dossier CDn)
        public int Piste => TagPiste > 0 ? TagPiste : NomPiste;
        public string Titre => !string.IsNullOrWhiteSpace(TagTitre) ? TagTitre.Trim() : NomTitre;
        public Groupe Groupe;
    }

    /// <summary>Ce que dit l'emplacement actuel d'un dossier.</summary>
    public class InfoDossier
    {
        public string Rel;                 // dossier relatif réel
        public string RelAlbum;            // dossier relatif sans les sous-dossiers techniques (CD1, FLAC…)
        public string SousFormat;          // ex. « FLAC » si le fichier est dans un sous-dossier de format
        public int Disque;                 // ex. 2 pour « CD 2 »
        public string Artiste, Album;      // tirés des noms de dossiers, nettoyés (null si rien d'exploitable)
        public string AlbumBrut;           // nom réel du dossier d'album (sans repère de disque), pour « garder le dossier actuel »
        public bool AlbumGenerique;        // « Inconnu », « Album inconnu »…
    }

    public enum Statut { Range, ADeplacer, AVerifier, InfosManquantes }

    public class Candidat
    {
        public string Origine;   // « Tags », « Dossier actuel », « Personnalisé »
        public string Artiste;
        public string Album;
        public override string ToString() => $"{Origine} : {Artiste}  /  {Album}";
    }

    public class Groupe
    {
        public int Id;
        public string DossierRel;
        public InfoDossier Dossier;
        public List<Fichier> Pistes = new List<Fichier>();
        public List<Candidat> Candidats = new List<Candidat>();
        public Candidat Choix;               // null = ne pas toucher
        public bool NePasToucher => Choix == null;
        public Statut Statut;
        public bool AlbumInconnu;
        public bool PistesEnDesaccord;
        public bool EstCompilation; // plusieurs artistes sans artiste de l'album : rangé sous le nom de l'œuvre (rangé dans « Various Artists »)
        public Groupe Majoritaire;           // pour les copains : le groupe de la majorité du même dossier (même album)
        public string AlbumCopains;          // tag album des copains du dossier (pour mettre le tag en accord)
        public List<string> Remarques = new List<string>();
        public string Description => string.Join(" ; ", Remarques);

        public Candidat Candidat(string origine) => Candidats.FirstOrDefault(c => c.Origine == origine);

        // Résultat après harmonisation (orthographe commune à toute la bibliothèque)
        public string ArtisteFinal, AlbumFinal;
        public string DossierActuelAffiche => DossierRel.Length == 0 ? "(racine)" : DossierRel;
    }

    public enum TypeOp { Deplacer, DejaEnPlace, DoublonIdentique, Ignore }

    public class Operation
    {
        public int Id;
        public TypeOp Type;
        public Fichier Fichier;
        public string Source;
        public string Cible;
        public long Taille;
        public DateTime Modif;
        public string Raison;   // pour Ignore / doublon / renommage
        public bool Renomme;    // nom changé pour éviter d'écraser un fichier différent
        public bool Doublon;
        public TypeOp AvantType; public string AvantCible, AvantRaison; // état avant le choix « doublon » (pour pouvoir le défaire)    // doublon de moindre qualité : envoyé dans le dossier des doublons (Bureau), annulable
        public bool MisDeCote;  // pochette en cache / fichier système en double : rangé dans _RangeurMusique\Mis de côté (jamais supprimé)
    }

    /// <summary>Correction de majuscules dans un tag : seule la casse change, rien d'autre.</summary>
    public class ModifTag
    {
        public Operation Op;
        public string Champ;          // ARTISTE, ARTISTE_ALBUM, ALBUM, TITRE
        public string[] Avant, Apres;
        public const char SepValeurs = '\u001F';
        public string AvantTexte => string.Join(" / ", Avant);
        public string ApresTexte => string.Join(" / ", Apres);
    }

    /// <summary>WAV réparé ou converti en FLAC : le nouveau fichier est écrit dans _RangeurMusique, le WAV d'origine part dans
    /// le dossier des originaux (Bureau), puis le nouveau fichier prend la place. Deux déplacements journalisés : annulables.</summary>
    public class OpWav
    {
        public Operation Op;
        public bool Flac;
        public bool Structure;      // fichier dont la structure est réparée (pas un WAV aux tags réparés)
        public string Raison;
        public Wav.Valeurs Imposees, Repli;
        public string Original;     // où part le WAV d'origine
        public string Temp;         // fichier écrit d'abord (dans _RangeurMusique)
        public string Final;        // place définitive du nouveau fichier
        public int IdSortie, IdEntree;
        public bool Fait;
        public string Erreur;
    }

    public class Plan
    {
        public string Racine, Destination;
        public string DossierDoublons; // null si l'option n'est pas cochée
        public List<Operation> Ops = new List<Operation>();
        public List<string> Avertissements = new List<string>();
        public int NbFichiersTotal;
        public List<(string Ancien, string Nouveau)> DossiersRenommes = new List<(string, string)>(); // majuscules seulement
        public List<string> DossiersVidesExistants = new List<string>(); // dossiers déjà vides avant le rangement (supprimés si l'option est cochée)
        public List<ModifTag> Tags = new List<ModifTag>();
        public List<OpWav> Wav = new List<OpWav>();
        public string DossierOriginauxStructure;
        public string DossierOriginauxWav; // majuscules corrigées dans les tags (artiste, artiste de l'album, album)
        public IEnumerable<Operation> Deplacements => Ops.Where(o => o.Type == TypeOp.Deplacer);
        /// <summary>Vrai s'il y a quoi que ce soit à faire : déplacement, tag, réparation (WAV, FLAC, structure), dossier à renommer ou à supprimer.</summary>
        public bool RienAFaire => !Deplacements.Any() && Tags.Count == 0 && Wav.Count == 0 && DossiersRenommes.Count == 0 && DossiersVidesExistants.Count == 0;
    }
}
