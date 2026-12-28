namespace KilnShaper.Core.Ops;

/// <summary>One smoothing step for one cell: the ground's surface moves toward the mean of the 3x3x3 cells around it, then
/// is made sharp again, so there is one partly filled cell between ground and air instead of a haze of thin ones.
/// Across a surface that is level, or even at any angle along the grid, three cells in a row hold "full, partly, empty":
/// their sum less one cell is the middle one's own fill. The same sum, averaged over the nine rows around it, is that fill
/// after smoothing. So even ground keeps every byte, what a bump loses its surroundings gain, a dip never gets deeper than
/// the lowest ground beside it, and slopes, walls, overhangs and ceilings follow the same rule.</summary>
internal static class SurfaceBlur
{
    private const int Full = 255, Surface = TerrainFragments.SubIsosurfaceFill + 1;
    /// <summary>The game's own ray through terrain passes cells this thin; a result this close to empty or full is one.</summary>
    private const int Thin = 8;
    /// <summary>Weaker than this, a soft edge adds no ground to empty cells: it would only leave a film.</summary>
    private const double WeakestFill = .01;

    // The 3x3x3 cells in x, y, z order: the middle one, and one step along each axis.
    private const int Middle = 13, X = 1, Y = 3, Z = 9;

    /// <summary>The fill (0–255) of the terrain or empty cell <paramref name="p"/> after one step at
    /// <paramref name="strength"/> (0–1).</summary>
    internal static int Fill(CellVolume v, CellPos p, int old, double strength)
    {
        if (!(strength > 0) || old == 0 && strength < WeakestFill) return old;
        Span<int> f = stackalloc int[27];
        if (!Read(v, p, old, f)) return old;

        int sum = 0;
        foreach (int fill in f) sum += fill;
        int axis = Facing(f);
        int own = f[Middle - axis] + old + f[Middle + axis];
        // Nine times the way the surface has to go, in fill steps. Level ground: exactly zero.
        int way = sum - 9 * own;
        int target = Target(sum);
        bool sharp = Math.Clamp(own - Full, 0, Full) == old;
        if (target == old || sharp && way == 0 || target < old && Sheet(f)) return old;

        if (strength == 1) return target;
        double next = sharp ? own + way / 9.0 * strength - Full : old + (target - old) * strength;
        int fillNow = (int)Math.Round(Math.Clamp(next, 0, Full), MidpointRounding.AwayFromZero);
        // A weak brush always gets on, unless the surface already lies within a thin cell of where it belongs.
        if (fillNow == old && Math.Abs(target - old) > Thin && (!sharp || next is > 0 and < Full))
            fillNow += target > old ? 1 : -1;
        return fillNow;
    }

    /// <summary>The fill after a whole step, from the sum of the 27 fills: sharp, without cells thinner than the game counts.</summary>
    private static int Target(int sum)
    {
        int fill = (int)Math.Round(sum / 9.0, MidpointRounding.AwayFromZero) - Full;
        return fill <= Thin ? 0 : fill >= Full - Thin ? Full : fill;
    }

    /// <summary>The fills around the cell. False when nothing can change: the same everywhere, a building piece right
    /// above (the ground that carries it stays), or a cell above or below that was not read. A building piece or an
    /// unread cell beside it counts as going on like the cell's own column, so ground runs level up to a wall.</summary>
    private static bool Read(CellVolume v, CellPos p, int old, Span<int> f)
    {
        var b = v.Bounds;
        if (p.Y <= b.Y || p.Y >= b.End.Y - 1) return false;
        var cells = v.Cells;
        int at = (int)b.Index(p), row = b.SizeX, layer = b.SizeX * b.SizeY;
        var above = cells[at + row];
        if (above.Class == MaterialClass.Block) return false;
        var below = cells[at - row];
        f[Middle] = old;
        f[Middle + Y] = above.IsAir ? 0 : above.Fill;
        f[Middle - Y] = below.Class == MaterialClass.Block ? Full : below.IsAir ? 0 : below.Fill;
        bool same = f[Middle + Y] == old && f[Middle - Y] == old;
        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            if (dx == 0 && dz == 0) continue;
            bool read = p.X + dx >= b.X && p.X + dx < b.End.X && p.Z + dz >= b.Z && p.Z + dz < b.End.Z;
            for (int dy = -1; dy <= 1; dy++)
            {
                int i = Middle + dz * Z + dy * Y + dx * X;
                int fill = f[Middle + dy * Y];
                if (read)
                {
                    var c = cells[at + dz * layer + dy * row + dx];
                    if (c.Class != MaterialClass.Block) fill = c.IsAir ? 0 : c.Fill;
                }
                f[i] = fill;
                same &= fill == old;
            }
        }
        return !same;
    }

    /// <summary>The step along the axis the surface faces most: up and down when in doubt.</summary>
    private static int Facing(ReadOnlySpan<int> f)
    {
        int x = 0, y = 0, z = 0;
        for (int i = 0; i < 27; i++)
        {
            int dx = i % 3 - 1, dy = i / 3 % 3 - 1, dz = i / 9 - 1;
            x += dx * f[i];
            y += dy * f[i];
            z += dz * f[i];
        }
        (x, y, z) = (Math.Abs(x), Math.Abs(y), Math.Abs(z));
        return y >= x && y >= z ? Y : x >= z ? X : Z;
    }

    /// <summary>A layer one cell thick (visible ground on four sides in one plane, none on the two others) has no inside to
    /// take ground from: it would be gone at once, so it stays.</summary>
    private static bool Sheet(ReadOnlySpan<int> f)
    {
        if (f[Middle] < Surface) return false;
        bool x = f[Middle - X] >= Surface && f[Middle + X] >= Surface, noX = f[Middle - X] < Surface && f[Middle + X] < Surface;
        bool y = f[Middle - Y] >= Surface && f[Middle + Y] >= Surface, noY = f[Middle - Y] < Surface && f[Middle + Y] < Surface;
        bool z = f[Middle - Z] >= Surface && f[Middle + Z] >= Surface, noZ = f[Middle - Z] < Surface && f[Middle + Z] < Surface;
        return noY && x && z || noX && y && z || noZ && x && y;
    }
}
