namespace PowerBay.Library;

/// <summary>Carátula de una pista: imagen embebida en las etiquetas o cover/folder/front.jpg|png junto al archivo.</summary>
public static class CoverArt
{
    private static readonly string[] Names = ["cover", "folder", "front", "album", "albumart"];
    private static readonly string[] Exts = [".jpg", ".jpeg", ".png"];

    public static byte[]? Load(string audioPath)
    {
        try
        {
            using var f = TagLib.File.Create(audioPath);
            var pic = f.Tag.Pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? f.Tag.Pictures.FirstOrDefault();
            if (pic is { Data.Count: > 0 }) return pic.Data.Data;
        }
        catch { /* sin etiquetas legibles: probar archivos sueltos */ }
        try
        {
            var dir = Path.GetDirectoryName(audioPath);
            if (dir is null) return null;
            foreach (var n in Names)
                foreach (var e in Exts)
                {
                    var p = Path.Combine(dir, n + e);
                    if (File.Exists(p)) return File.ReadAllBytes(p);
                }
        }
        catch { }
        return null;
    }
}
