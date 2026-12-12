using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EQLDamageMeter.Models;
using EQLDamageMeter.Services;

namespace EQLDamageMeter.Verify;

internal static partial class Program
{
    private static void RunSpellIconTests()
    {
        var install = Directory.CreateTempSubdirectory("eqdm-icons-").FullName;
        try
        {
            var modern = Directory.CreateDirectory(Path.Combine(install, "uifiles", "default_modern"));
            var classic = Directory.CreateDirectory(Path.Combine(install, "uifiles", "default"));
            WriteIconTestSheet(Path.Combine(modern.FullName, "Spells01.tga"), (0, 40), (2, 42), (35, 75));
            WriteIconTestSheet(Path.Combine(modern.FullName, "Spells04.tga"), (10, 118));
            File.WriteAllBytes(Path.Combine(modern.FullName, "Spells03.tga"), [1, 2, 3]);
            WriteIconTestSheet(Path.Combine(classic.FullName, "Spells01.tga"), (2, 51));
            WriteIconTestSheet(Path.Combine(classic.FullName, "Spells02.tga"), (0, 66));
            WriteIconTestSheet(Path.Combine(classic.FullName, "Spells03.tga"), (0, 102));
            File.WriteAllLines(Path.Combine(install, "spells_us.txt"),
            [
                SpellRow(6906, "Spirit of the Puma", "100", "2", "211"),
                SpellRow(74067, "Slugs Healing", "20", "118", "134"),
                SpellRow(80000, "Spirit of the Puma II", "100", "35", "211"),
                SpellRow(80001, "Spirit of the Puma III", "100", "9000", "211"),
                SpellRow(80002, "Spirit of the Puma IV", "100", "", "211"),
                SpellRow(80003, "Pillage Enchantment", "0", "36", "228"),
                SpellRow(80004, "Zero Cell", "100", "0", "211"),
                SpellRow(80005, "Harm Touch", "100", "72", "314"),
                SpellRow(80006, "Malformed Icon", "20", "invalid", "134"),
                SpellRow(80007, "Truncated Icon", "20", "", "", truncateBeforeIcon: true)
            ]);
            File.WriteAllText(Path.Combine(install, "spells_us_str.txt"), "");
            var catalog = SpellDataCatalog.TryLoadFromInstallDirectory(install);
            Check("Spell icon fixture loads", catalog is not null);
            if (catalog is null) return;

            Check("Puma uses the real hotbar field, not the adjacent values",
                catalog.TryFind("Spirit of the Puma", out var puma) && puma!.IconId == 2 &&
                HasIconTestPixel(catalog.GetIcon(puma), 42));
            Check("Slugs Healing uses the correct cell on a later sheet",
                HasIconTestPixel(catalog.GetIcon("Slugs Healing"), 118));
            Check("The exact ranked spell can have different art",
                HasIconTestPixel(catalog.GetIcon("Spirit of the Puma II"), 75));
            Check("A missing rank or unavailable rank icon falls back to the base spell",
                HasIconTestPixel(catalog.GetIcon("Spirit of the Puma III"), 42) &&
                HasIconTestPixel(catalog.GetIcon("Spirit of the Puma IV"), 42) &&
                HasIconTestPixel(catalog.GetIcon("Spirit of the Puma XI"), 42));
            Check("Missing sheet falls back to the other installed skin",
                HasIconTestPixel(catalog.GetIcon("Pillage Enchantment"), 66));
            Check("A spell-backed ability can use authentic client art even if a sheet is corrupt",
                HasIconTestPixel(catalog.GetAbilityIcon("Harm Touch"), 102));
            Check("Atlas cell zero is valid, but invalid and absent fields aren't zero",
                HasIconTestPixel(catalog.GetIcon("Zero Cell"), 40) &&
                catalog.GetIcon("Malformed Icon") is null &&
                catalog.TryFind("Truncated Icon", out _) && catalog.GetIcon("Truncated Icon") is null);
            Check("Unknown skill does not borrow art from an unrelated spell",
                ReferenceEquals(catalog.GetAbilityIcon("Kick"), SpellIconAtlas.GenericIcon));

            catalog.SetIconStyle(SpellIconStyle.Classic);
            Check("Changing styles prioritizes the selected skin and still allows a sheet fallback",
                HasIconTestPixel(catalog.GetIcon("Spirit of the Puma"), 51) &&
                HasIconTestPixel(catalog.GetIcon("Slugs Healing"), 118));
        }
        finally
        {
            Directory.Delete(install, recursive: true);
        }

        static string SpellRow(int id, string name, string before, string icon, string after,
            bool truncateBeforeIcon = false)
        {
            var fields = MakeSpellLine(id, name, 1500, 0, 0, 0).Split('^');
            fields[75] = before;
            fields[76] = icon;
            fields[77] = after;
            return string.Join('^', fields, 0, truncateBeforeIcon ? 76 : fields.Length);
        }
    }

    private static void WriteIconTestSheet(string path, params (int Cell, byte Blue)[] cells)
    {
        // A 32-bit top-origin TGA with a non-symmetric pixel in each selected icon.
        const int size = 256;
        var tga = new byte[18 + size * size * 4];
        tga[2] = 2;
        tga[13] = tga[15] = 1;
        tga[16] = 32;
        tga[17] = 0x28;
        foreach (var (cell, blue) in cells)
        {
            var x = cell % 6 * 40 + 13;
            var y = cell / 6 * 40 + 24;
            var offset = 18 + (y * size + x) * 4;
            tga[offset] = blue;
            tga[offset + 3] = 255;
        }
        File.WriteAllBytes(path, tga);
    }

    private static bool HasIconTestPixel(ImageSource? icon, byte blue)
    {
        if (icon is not BitmapSource { PixelWidth: 40, PixelHeight: 40 } bitmap) return false;
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(13, 24, 1, 1), pixel, 4, 0);
        return pixel[0] == blue && pixel[3] == 255;
    }
}
