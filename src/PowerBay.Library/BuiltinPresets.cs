namespace PowerBay.Library;

/// <summary>Presets incluidos de PowerBay (curvas propias). El primero es "Plano".</summary>
public static class BuiltinPresets
{
    private static EqPreset G(string name, double preamp, params double[] g) =>
        new(0, name, "builtin", "graphic", preamp, EqBuiltins.GraphicFreqs.Select((f, i) => new EqBandSpec("peak", f, EqBuiltins.GraphicQ, g[i])).ToList());
    private static EqPreset P(string name, double preamp, params EqBandSpec[] b) => new(0, name, "builtin", "parametric", preamp, b);
    private static EqBandSpec B(string t, double f, double q, double g) => new(t, f, q, g);

    //                                  31   62  125  250  500   1k   2k   4k   8k  16k
    public static readonly IReadOnlyList<EqPreset> All =
    [
        G("Plano",              0,      0,   0,   0,   0,   0,   0,   0,   0,   0,   0),
        G("Graves",            -6,      6,   5,   4,   2,   0,   0,   0,   0,   0,   0),
        G("Graves extremos",   -9,      9,   8,   6,   3,   0,   0,   0,   0,   0,   0),
        G("Graves y agudos",   -6,      5,   4,   2,   0,  -1,  -1,   0,   2,   4,   5),
        G("Agudos",            -6,      0,   0,   0,   0,   0,   1,   3,   5,   6,   6),
        G("Clásica",           -3,      0,   0,   0,   0,   0,   0,  -2,  -3,  -3,  -4),
        G("Dance",             -6,      6,   5,   3,   0,   0,  -2,  -2,  -1,   2,   3),
        G("Rock",              -6,      5,   3,   1,  -2,  -1,   2,   4,   5,   5,   5),
        G("Techno",            -7,      5,   4,   0,  -3,  -2,   0,   3,   5,   6,   5),
        G("Altavoz",           -6,     -3,  -2,   2,   3,   4,   4,   4,   3,   2,   1),
        G("En vivo",           -4,     -3,  -2,   1,   2,   3,   3,   2,   2,   2,   1),
        G("Medios",            -5,     -4,  -3,  -1,   2,   4,   4,   2,   0,  -3,  -4),
        G("Pop",               -5,      2,   4,   4,   2,   0,  -1,  -1,   1,   3,   3),
        G("Suave",             -3,      3,   2,   1,   0,  -1,  -3,  -4,  -5,  -5,  -4),
        G("Graves suaves",     -3,      3,   3,   2,   0,   0,   0,   0,   0,   0,   0),
        G("Agudos suaves",     -3,      0,   0,   0,   0,   0,   0,   2,   3,   3,   3),
        P("Tono: graves",      -6,  B("lowshelf", 100, 0.71, 6)),
        P("Tono: agudos",      -5,  B("highshelf", 8000, 0.71, 5)),
        P("Tono: graves y agudos", -7, B("lowshelf", 100, 0.71, 6), B("highshelf", 8000, 0.71, 5)),
        P("Medios (paramétrico)", -6, B("peak", 1500, 0.9, 5), B("lowshelf", 200, 0.9, -3), B("highshelf", 12000, 0.7, -3)),
        P("Graves con pegada", -8, B("lowshelf", 120, 1.5, 8)),
        P("Claridad",          -5,  B("highshelf", 3500, 1.0, 5)),
        P("Voz",               -5,  B("peak", 1500, 1.0, 4), B("lowshelf", 80, 0.9, -6), B("highshelf", 9000, 0.8, -4)),
    ];
}
