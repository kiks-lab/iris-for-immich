global using static Iris.Langue;
using System.Globalization;

namespace Iris;

/// Iris parle anglais et français. Chaque texte est écrit dans les deux langues au même endroit : Tr("français", "English")
/// dans le code, {local:Tr Fr='français', En='English'} dans les écrans.
public static class Langue
{
    /// Choix fait dans Paramètres : « fr », « en », ou « » pour suivre la langue de Windows. Lu avant tout le reste.
    static readonly string File_ = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Iris", "langue.txt");

    public static string Choice { get; } = Read();

    /// Vrai : Iris est en anglais. Fixé au lancement (seul Iris.Verif le change).
    public static bool En { get; set; } = Choice.Length > 0 ? Choice == "en" : !WindowsInFrench();

    /// Dates, nombres et ordre alphabétique : « 18 December 2026 » ou « 18 décembre 2026 ».
    public static CultureInfo Culture => En ? English : French;
    static readonly CultureInfo English = new("en-GB"), French = new("fr-FR");

    public static string Tr(string fr, string en) => En ? en : fr;

    /// « 1 photo », « 3 photos » : one si n vaut 1 (0 aussi en français), sinon many.
    public static string Tr(int n, string frOne, string frMany, string enOne, string enMany) =>
        En ? (n == 1 ? enOne : enMany) : (n is 0 or 1 ? frOne : frMany);

    /// Pris en compte au prochain lancement d'Iris.
    public static void Save(string choice)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        File.WriteAllText(File_, choice);
    }

    static string Read()
    {
        try { return File.ReadAllText(File_).Trim() is ("fr" or "en") and var c ? c : ""; }
        catch (Exception) { return ""; } // jamais choisi
    }

    /// La langue d'affichage de Windows. Pas CurrentUICulture (dans la version installée, elle suit la langue imposée à la précédente
    /// ouverture), ni la liste des langues préférées (elle peut dire « en-US » sur un Windows affiché en français).
    static bool WindowsInFrench() => OperatingSystem.IsWindows()
        ? (GetUserDefaultUILanguage() & 0x3FF) == 0x0C // les 10 premiers bits : la langue, sans le pays ; 0x0C : français
        : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fr";

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern ushort GetUserDefaultUILanguage();
}
