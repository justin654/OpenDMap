using Avalonia.Media;

namespace OpenDMap.App;

/// <summary>Lines on a grid of 24 by 24, from Tabler Icons (licenses/tabler-icons). <see cref="Icon"/> draws them.</summary>
internal static class Icons
{
    public static readonly Geometry MoveView = Of(
        "M8 13v-7.5a1.5 1.5 0 0 1 3 0v6.5 M11 5.5v-2a1.5 1.5 0 1 1 3 0v8.5 M14 5.5a1.5 1.5 0 0 1 3 0v6.5 M17 7.5a1.5 1.5 0 0 1 "
        + "3 0v8.5a6 6 0 0 1 -6 6h-2h.208a6 6 0 0 1 -5.012 -2.7a69.74 69.74 0 0 1 -.196 -.3c-.312 -.479 -1.407 -2.388 -3.286 "
        + "-5.728a1.5 1.5 0 0 1 .536 -2.022a1.867 1.867 0 0 1 2.28 .28l1.47 1.47");
    public static readonly Geometry Select = Of(
        "M7.904 17.563a1.2 1.2 0 0 0 2.228 .308l2.09 -3.093l4.907 4.907a1.067 1.067 0 0 0 1.509 0l1.047 -1.047a1.067 1.067 0 0 "
        + "0 0 -1.509l-4.907 -4.907l3.113 -2.09a1.2 1.2 0 0 0 -.309 -2.228l-13.582 -3.904l3.904 13.563");
    public static readonly Geometry Place = Of(
        "M21 12.5v-4.509a1.98 1.98 0 0 0 -1 -1.717l-7 -4.008a2.016 2.016 0 0 0 -2 0l-7 4.007c-.619 .355 -1 1.01 -1 "
        + "1.718v8.018c0 .709 .381 1.363 1 1.717l7 4.008a2.016 2.016 0 0 0 2 0 M12 22v-10 M12 12l8.73 -5.04 M3.27 6.96l8.73 5.04 "
        + "M16 19h6 M19 16v6");
    public static readonly Geometry Paint = Of(
        "M3 21v-4a4 4 0 1 1 4 4h-4 M21 3a16 16 0 0 0 -12.8 10.2 M21 3a16 16 0 0 1 -10.2 12.8 M10.6 9a9 9 0 0 1 4.4 4.4");
    public static readonly Geometry Water = Of(
        "M7.502 19.423c2.602 2.105 6.395 2.105 8.996 0c2.602 -2.105 3.262 -5.708 1.566 -8.546l-4.89 -7.26c-.42 -.625 -1.287 -.803 "
        + "-1.936 -.397a1.376 1.376 0 0 0 -.41 .397l-4.893 7.26c-1.695 2.838 -1.035 6.441 1.567 8.546");
    public static readonly Geometry Blocked = Of("M3 12a9 9 0 1 0 18 0a9 9 0 1 0 -18 0 M5.7 5.7l12.6 12.6");
    public static readonly Geometry CellFlags = Of("M5 5v16 M5 5h11l-2.5 4l2.5 4h-11");
    public static readonly Geometry Regions = Of(
        "M4 6a2 2 0 0 1 2 -2h3 M4 11v2 M4 18a2 2 0 0 0 2 2h3 M15 4h3a2 2 0 0 1 2 2 M20 11v2 M15 20h3a2 2 0 0 0 2 -2 M9 9h6v6h-6z");
    public static readonly Geometry Heights = Of(
        "M3 20h18l-6.921 -14.612a2.3 2.3 0 0 0 -4.158 0l-6.921 14.612 M7.5 11l2 2.5l2.5 -2.5l2 3l2.5 -2");
    public static readonly Geometry GroundTypes = Of(
        "M4 4h6v6h-6l0 -6 M14 4h6v6h-6l0 -6 M4 14h6v6h-6l0 -6 M14 17a3 3 0 1 0 6 0a3 3 0 1 0 -6 0");
    public static readonly Geometry Exit = Of("M13 12v.01 M3 21h18 M5 21v-16a2 2 0 0 1 2 -2h7.5m2.5 10.5v7.5 M14 7h7m-3 -3l3 3l-3 3");

    public static readonly Geometry Area = Of("M3 5a2 2 0 0 1 2 -2h14a2 2 0 0 1 2 2v14a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-14");
    public static readonly Geometry Fill = Of(
        "M4 7a8 4 0 1 0 16 0a8 4 0 1 0 -16 0 M4 7c0 .664 .088 1.324 .263 1.965l2.737 10.035c.5 1.5 2.239 2 5 2s4.5 -.5 5 "
        + "-2c.333 -1 1.246 -4.345 2.737 -10.035a7.45 7.45 0 0 0 .263 -1.965");
    public static readonly Geometry Stamp = Of(
        "M21 17.85h-18c0 -4.05 1.421 -4.05 3.79 -4.05c5.21 0 1.21 -4.59 1.21 -6.8a4 4 0 1 1 8 0c0 2.21 -4 6.8 1.21 6.8c2.369 0 "
        + "3.79 0 3.79 4.05 M5 21h14");
    public static readonly Geometry Spline = Of(
        "M3 19a2 2 0 1 0 4 0a2 2 0 0 0 -4 0 M17 5a2 2 0 1 0 4 0a2 2 0 0 0 -4 0 M5 17c0 -7 14 -3 14 -10");
    public static readonly Geometry PortalGraph = Of(
        "M6 6a3 3 0 1 0 0 6a3 3 0 0 0 0 -6 M18 4a3 3 0 1 0 0 6a3 3 0 0 0 0 -6 M17 15a3 3 0 1 0 0 6a3 3 0 0 0 0 -6 "
        + "M8.7 7.8l6.6 -1.1 M8.5 10.6l6.1 5.6");
    public static readonly Geometry Erase = Of(
        "M19 20h-10.5l-4.21 -4.3a1 1 0 0 1 0 -1.41l10 -10a1 1 0 0 1 1.41 0l5 5a1 1 0 0 1 0 1.41l-9.2 9.3 M18 13.3l-6.3 -6.3");
    public static readonly Geometry Cut = Of(
        "M4 17a3 3 0 1 0 6 0a3 3 0 1 0 -6 0 M14 17a3 3 0 1 0 6 0a3 3 0 1 0 -6 0 M9.15 14.85l8.85 -10.85 M6 4l8.85 10.85");
    public static readonly Geometry Copy = Of(
        "M7 9.667a2.667 2.667 0 0 1 2.667 -2.667h8.666a2.667 2.667 0 0 1 2.667 2.667v8.666a2.667 2.667 0 0 1 -2.667 "
        + "2.667h-8.666a2.667 2.667 0 0 1 -2.667 -2.667l0 -8.666 M4.012 16.737a2.005 2.005 0 0 1 -1.012 -1.737v-10c0 -1.1 .9 -2 "
        + "2 -2h10c.75 0 1.158 .385 1.5 1");
    public static readonly Geometry Paste = Of(
        "M9 5h-2a2 2 0 0 0 -2 2v12a2 2 0 0 0 2 2h10a2 2 0 0 0 2 -2v-12a2 2 0 0 0 -2 -2h-2 M9 5a2 2 0 0 1 2 -2h2a2 2 0 0 1 2 "
        + "2a2 2 0 0 1 -2 2h-2a2 2 0 0 1 -2 -2");
    public static readonly Geometry Duplicate = Of(
        "M7 9.667a2.667 2.667 0 0 1 2.667 -2.667h8.666a2.667 2.667 0 0 1 2.667 2.667v8.666a2.667 2.667 0 0 1 -2.667 "
        + "2.667h-8.666a2.667 2.667 0 0 1 -2.667 -2.667l0 -8.666 M4.012 16.737a2 2 0 0 1 -1.012 -1.737v-10c0 -1.1 .9 -2 2 "
        + "-2h10c.75 0 1.158 .385 1.5 1 M11 14h6 M14 11v6");
    public static readonly Geometry Delete = Of(
        "M4 7l16 0 M10 11l0 6 M14 11l0 6 M5 7l1 12a2 2 0 0 0 2 2h8a2 2 0 0 0 2 -2l1 -12 M9 7v-3a1 1 0 0 1 1 -1h4a1 1 0 0 1 1 "
        + "1v3");
    public static readonly Geometry SelectAll = Of(
        "M8 9a1 1 0 0 1 1 -1h6a1 1 0 0 1 1 1v6a1 1 0 0 1 -1 1h-6a1 1 0 0 1 -1 -1l0 -6 M12 20v.01 M16 20v.01 M8 20v.01 M4 "
        + "20v.01 M4 16v.01 M4 12v.01 M4 8v.01 M4 4v.01 M8 4v.01 M12 4v.01 M16 4v.01 M20 4v.01 M20 8v.01 M20 12v.01 M20 16v.01 "
        + "M20 20v.01");
    public static readonly Geometry Undo = Of("M9 14l-4 -4l4 -4 M5 10h11a4 4 0 1 1 0 8h-1");
    public static readonly Geometry Redo = Of("M15 14l4 -4l-4 -4 M19 10h-11a4 4 0 1 0 0 8h1");
    public static readonly Geometry Move = Of(
        "M18 9l3 3l-3 3 M15 12h6 M6 9l-3 3l3 3 M3 12h6 M9 18l3 3l3 -3 M12 15v6 M15 6l-3 -3l-3 3 M12 3v6");

    public static readonly Geometry Program = Of(
        "M12 18.5l-3 -1.5l-6 3v-13l6 -3l6 3l6 -3v7.5 M9 4v13 M15 7v5.5 M21.121 20.121a3 3 0 1 0 -4.242 0c.418 .419 1.125 1.045 "
        + "2.121 1.879c1.051 -.89 1.759 -1.516 2.121 -1.879 M19 18v.01");
    public static readonly Geometry Save = Of(
        "M6 4h10l4 4v10a2 2 0 0 1 -2 2h-12a2 2 0 0 1 -2 -2v-12a2 2 0 0 1 2 -2 M10 14a2 2 0 1 0 4 0a2 2 0 1 0 -4 0 M14 4l0 4l-6 "
        + "0l0 -4");
    public static readonly Geometry WholeMap = Of(
        "M4 8v-2a2 2 0 0 1 2 -2h2 M4 16v2a2 2 0 0 0 2 2h2 M16 4h2a2 2 0 0 1 2 2v2 M16 20h2a2 2 0 0 0 2 -2v-2");
    public static readonly Geometry ZoomOut = Of("M3 10a7 7 0 1 0 14 0a7 7 0 1 0 -14 0 M7 10l6 0 M21 21l-6 -6");
    public static readonly Geometry ZoomIn = Of("M3 10a7 7 0 1 0 14 0a7 7 0 1 0 -14 0 M7 10l6 0 M10 7l0 6 M21 21l-6 -6");
    public static readonly Geometry Folded = Of("M9 6l6 6l-6 6");
    public static readonly Geometry Unfolded = Of("M6 9l6 6l6 -6");
    public static readonly Geometry SmallPicture = Of(
        "M15 8h.01 M3 6a3 3 0 0 1 3 -3h12a3 3 0 0 1 3 3v12a3 3 0 0 1 -3 3h-12a3 3 0 0 1 -3 -3v-12 M3 16l5 -5c.928 -.893 2.072 "
        + "-.893 3 0l5 5 M14 14l1 -1c.928 -.893 2.072 -.893 3 0l3 3");

    public static readonly Geometry Seen = Of(
        "M10 12a2 2 0 1 0 4 0a2 2 0 0 0 -4 0 M21 12c-2.4 4 -5.4 6 -9 6c-3.6 0 -6.6 -2 -9 -6c2.4 -4 5.4 -6 9 -6c3.6 0 6.6 2 9 6");
    public static readonly Geometry Hidden = Of(
        "M10.585 10.587a2 2 0 0 0 2.829 2.828 M16.681 16.673a8.717 8.717 0 0 1 -4.681 1.327c-3.6 0 -6.6 -2 -9 -6c1.272 -2.12 "
        + "2.712 -3.678 4.32 -4.674m2.86 -1.146a9.055 9.055 0 0 1 1.82 -.18c3.6 0 6.6 2 9 6c-.666 1.11 -1.379 2.067 -2.138 2.87 "
        + "M3 3l18 18");
    public static readonly Geometry Effects = Of(
        "M16 18a2 2 0 0 1 2 2a2 2 0 0 1 2 -2a2 2 0 0 1 -2 -2a2 2 0 0 1 -2 2m0 -12a2 2 0 0 1 2 2a2 2 0 0 1 2 -2a2 2 0 0 1 -2 "
        + "-2a2 2 0 0 1 -2 2m-7 12a6 6 0 0 1 6 -6a6 6 0 0 1 -6 -6a6 6 0 0 1 -6 6a6 6 0 0 1 6 6");
    public static readonly Geometry Sounds = Of(
        "M15 8a5 5 0 0 1 0 8 M17.7 5a9 9 0 0 1 0 14 M6 15h-2a1 1 0 0 1 -1 -1v-4a1 1 0 0 1 1 -1h2l3.5 -4.5a.8 .8 0 0 1 1.5 "
        + ".5v14a.8 .8 0 0 1 -1.5 .5l-3.5 -4.5");
    public static readonly Geometry Npc = Of(
        "M8 7a4 4 0 1 0 8 0a4 4 0 0 0 -8 0 M6 21v-2a4 4 0 0 1 4 -4h4a4 4 0 0 1 4 4v2");
    public static readonly Geometry Monster = Of(
        "M12 3a9 9 0 0 1 9 9c0 3.074 -1.676 5.59 -3.493 7.395a2 2 0 0 1 -1.414 .605h-8.186a2 2 0 0 1 -1.414 -.605c-1.817 "
        + "-1.805 -3.493 -4.321 -3.493 -7.395a9 9 0 0 1 9 -9 M9 10h.01 M15 10h.01 M9.5 15h5");
    public static readonly Geometry Play = Of("M7 4v16l13 -8z");
    public static readonly Geometry Symmetry = Of("M12 3l0 18 M16 7l0 10l5 0l-5 -10 M8 7l0 10l-5 0l5 -10");
    public static readonly Geometry FlipHorizontal = Of("M12 4v16 M3 12h6m-3 -3l-3 3l3 3 M21 12h-6m3 -3l3 3l-3 3");
    public static readonly Geometry FlipVertical = Of("M4 12h16 M12 3v6m-3 -3l3 -3l3 3 M12 21v-6m-3 3l3 3l3 -3");
    public static readonly Geometry Rotate = Of("M4.05 11a8 8 0 1 1 .5 4m-.5 5v-5h5");
    public static readonly Geometry Grid = Of("M3 6h18 M3 12h18 M3 18h18 M6 3v18 M12 3v18 M18 3v18");
    public static readonly Geometry Standing = Of(
        "M21 16.008v-8.018a1.98 1.98 0 0 0 -1 -1.717l-7 -4.008a2.016 2.016 0 0 0 -2 0l-7 4.008c-.619 .355 -1 1.01 -1 "
        + "1.718v8.018c0 .709 .381 1.363 1 1.717l7 4.008a2.016 2.016 0 0 0 2 0l7 -4.008c.619 -.355 1 -1.01 1 -1.718 M12 22v-10 "
        + "M12 12l8.73 -5.04 M3.27 6.96l8.73 5.04");
    public static readonly Geometry Plus = Of("M12 5l0 14 M5 12l14 0");
    public static readonly Geometry Change = Of(
        "M3 4a1 1 0 0 1 1 -1h4a1 1 0 0 1 1 1v4a1 1 0 0 1 -1 1h-4a1 1 0 0 1 -1 -1l0 -4 M15 16a1 1 0 0 1 1 -1h4a1 1 0 0 1 1 "
        + "1v4a1 1 0 0 1 -1 1h-4a1 1 0 0 1 -1 -1l0 -4 M21 11v-3a2 2 0 0 0 -2 -2h-6l3 3m0 -6l-3 3 M3 13v3a2 2 0 0 0 2 2h6l-3 -3m0 "
        + "6l3 -3");
    public static readonly Geometry Up = Of("M12 5l0 14 M18 11l-6 -6 M6 11l6 -6");
    public static readonly Geometry Down = Of("M12 5l0 14 M18 13l-6 6 M6 13l6 6");
    public static readonly Geometry Across = Of("M7 8l-4 4l4 4 M17 8l4 4l-4 4 M3 12l18 0");
    public static readonly Geometry UpAndDown = Of("M8 7l4 -4l4 4 M8 17l4 4l4 -4 M12 3l0 18");

    // two of our own on the same grid
    public static readonly Geometry Ground = Of("M12 5l9 7l-9 7l-9 -7z M7.5 8.5l9 7 M16.5 8.5l-9 7");
    public static readonly Geometry Lying = Of("M12 6l9 6l-9 6l-9 -6z");

    private static Geometry Of(string path) => Geometry.Parse(path);
}
