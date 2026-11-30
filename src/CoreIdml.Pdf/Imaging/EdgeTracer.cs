namespace CoreIdml.Pdf.Imaging;

/// <summary>
/// Turns a grid of inside/outside cells into closed polygons along the cell edges: the contours of a detect-edges or
/// alpha-channel clipping path computed from the pixels (when the IDML does not hold the path InDesign computed).
/// </summary>
internal static class EdgeTracer
{
    /// <summary>
    /// The outlines of the inside cells of <paramref name="mask"/> (<paramref name="width"/> by <paramref name="height"/>,
    /// row by row), in cell-corner coordinates, simplified to within <paramref name="tolerance"/> cells. Outer contours
    /// run clockwise (y down), holes counter-clockwise, so the nonzero and the even-odd rule both fill them right.
    /// Without <paramref name="insideEdges"/> the holes are filled first (InDesign's Include Inside Edges off).
    /// <paramref name="inset"/> cells shrinks the shape (a negative one grows it), as Inset Frame does. Contours
    /// enclosing less than <paramref name="minArea"/> cells are dropped.
    /// </summary>
    public static List<List<(double X, double Y)>> Trace(bool[] mask, int width, int height, bool insideEdges, double inset, double tolerance, double minArea)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(mask.Length, width * height);
        var cells = (bool[])mask.Clone();
        if (!insideEdges)
        {
            FillHoles(cells, width, height);
        }
        if (inset != 0)
        {
            Inset(cells, width, height, inset);
        }
        var contours = new List<List<(double X, double Y)>>();
        foreach (var loop in Loops(cells, width, height))
        {
            if (Math.Abs(Area(loop)) < minArea)
            {
                continue;
            }
            var simplified = Simplify(loop, tolerance);
            if (simplified.Count >= 3)
            {
                contours.Add(simplified);
            }
        }
        return contours;
    }

    /// <summary>Signed area (positive for a clockwise contour, y down).</summary>
    public static double Area(IReadOnlyList<(double X, double Y)> points)
    {
        var area = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            var (a, b) = (points[i], points[(i + 1) % points.Count]);
            area += (a.X * b.Y) - (b.X * a.Y);
        }
        return area / 2;
    }

    /// <summary>Fills every outside cell that cannot reach the grid's border through outside cells (4-connected).</summary>
    private static void FillHoles(bool[] cells, int width, int height)
    {
        var reached = new bool[cells.Length];
        var stack = new Stack<int>();
        void Seed(int i)
        {
            if (!cells[i] && !reached[i])
            {
                reached[i] = true;
                stack.Push(i);
            }
        }
        for (var x = 0; x < width; x++)
        {
            Seed(x);
            Seed(((height - 1) * width) + x);
        }
        for (var y = 0; y < height; y++)
        {
            Seed(y * width);
            Seed((y * width) + width - 1);
        }
        while (stack.Count > 0)
        {
            var i = stack.Pop();
            var (x, y) = (i % width, i / width);
            if (x > 0)
            {
                Seed(i - 1);
            }
            if (x < width - 1)
            {
                Seed(i + 1);
            }
            if (y > 0)
            {
                Seed(i - width);
            }
            if (y < height - 1)
            {
                Seed(i + width);
            }
        }
        for (var i = 0; i < cells.Length; i++)
        {
            cells[i] |= !reached[i];
        }
    }

    /// <summary>
    /// Shrinks the inside by <paramref name="inset"/> cells (grows it when negative): a cell stays inside when its centre
    /// is farther than the inset from every outside cell's centre (Euclidean distance transform). The grid's border
    /// counts as outside, as the image ends there.
    /// </summary>
    private static void Inset(bool[] cells, int width, int height, double inset)
    {
        var grow = inset < 0;
        // Distance (squared) from each cell to the nearest cell of the other kind.
        var distance = SquaredDistance(cells, width, height, target: grow, borderIsTarget: !grow);
        var limit = inset * inset;
        for (var i = 0; i < cells.Length; i++)
        {
            cells[i] = grow ? cells[i] || distance[i] <= limit : cells[i] && distance[i] > limit;
        }
    }

    /// <summary>Squared distance from each cell to the nearest cell whose value is <paramref name="target"/> (Felzenszwalb and Huttenlocher).</summary>
    private static double[] SquaredDistance(bool[] cells, int width, int height, bool target, bool borderIsTarget)
    {
        const double Far = 1e20;
        // With the border as a target, the grid is padded by one target cell on every side.
        var pad = borderIsTarget ? 1 : 0;
        var (w, h) = (width + (2 * pad), height + (2 * pad));
        var grid = new double[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var (cx, cy) = (x - pad, y - pad);
                var inside = cx >= 0 && cy >= 0 && cx < width && cy < height;
                grid[(y * w) + x] = (inside ? cells[(cy * width) + cx] == target : borderIsTarget) ? 0 : Far;
            }
        }
        var size = Math.Max(w, h);
        var f = new double[size];
        var d = new double[size];
        var v = new int[size];
        var z = new double[size + 1];
        for (var x = 0; x < w; x++)
        {
            for (var y = 0; y < h; y++)
            {
                f[y] = grid[(y * w) + x];
            }
            Transform1D(f, h, d, v, z);
            for (var y = 0; y < h; y++)
            {
                grid[(y * w) + x] = d[y];
            }
        }
        for (var y = 0; y < h; y++)
        {
            Array.Copy(grid, y * w, f, 0, w);
            Transform1D(f, w, d, v, z);
            Array.Copy(d, 0, grid, y * w, w);
        }
        var result = new double[width * height];
        for (var y = 0; y < height; y++)
        {
            Array.Copy(grid, ((y + pad) * w) + pad, result, y * width, width);
        }
        return result;
    }

    private static void Transform1D(double[] f, int n, double[] d, int[] v, double[] z)
    {
        var k = 0;
        v[0] = 0;
        z[0] = double.NegativeInfinity;
        z[1] = double.PositiveInfinity;
        for (var q = 1; q < n; q++)
        {
            double s;
            while (true)
            {
                var p = v[k];
                s = ((f[q] + ((double)q * q)) - (f[p] + ((double)p * p))) / (2.0 * (q - p));
                if (s > z[k] || k == 0)
                {
                    break;
                }
                k--;
            }
            if (s <= z[k] && k == 0)
            {
                v[0] = q;
                z[1] = double.PositiveInfinity;
                continue;
            }
            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = double.PositiveInfinity;
        }
        k = 0;
        for (var q = 0; q < n; q++)
        {
            while (z[k + 1] < q)
            {
                k++;
            }
            var p = v[k];
            d[q] = (((double)q - p) * (q - p)) + f[p];
        }
    }

    /// <summary>
    /// The boundary loops of the inside cells, along cell edges, the inside on the right of each edge (y down): outer
    /// contours clockwise, holes counter-clockwise. Where two inside cells touch only at a corner, the loop turns
    /// right there, so they are separate shapes.
    /// </summary>
    private static List<List<(double X, double Y)>> Loops(bool[] cells, int width, int height)
    {
        bool Inside(int x, int y) => x >= 0 && y >= 0 && x < width && y < height && cells[(y * width) + x];
        var stride = width + 1;
        // Up to two edges leave each corner; direction 0 east, 1 south, 2 west, 3 north.
        var first = new sbyte[stride * (height + 1)];
        var second = new sbyte[first.Length];
        Array.Fill(first, (sbyte)-1);
        Array.Fill(second, (sbyte)-1);
        void Add(int x, int y, int direction)
        {
            var at = (y * stride) + x;
            if (first[at] < 0)
            {
                first[at] = (sbyte)direction;
            }
            else
            {
                second[at] = (sbyte)direction;
            }
        }
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (!cells[(y * width) + x])
                {
                    continue;
                }
                if (!Inside(x, y - 1))
                {
                    Add(x, y, 0);
                }
                if (!Inside(x + 1, y))
                {
                    Add(x + 1, y, 1);
                }
                if (!Inside(x, y + 1))
                {
                    Add(x + 1, y + 1, 2);
                }
                if (!Inside(x - 1, y))
                {
                    Add(x, y + 1, 3);
                }
            }
        }
        ReadOnlySpan<int> dx = [1, 0, -1, 0];
        ReadOnlySpan<int> dy = [0, 1, 0, -1];
        var loops = new List<List<(double X, double Y)>>();
        for (var start = 0; start < first.Length; start++)
        {
            while (first[start] >= 0)
            {
                var loop = new List<(double X, double Y)>();
                var (x, y) = (start % stride, start / stride);
                var direction = Take(start, -1);
                while (true)
                {
                    loop.Add((x, y));
                    (x, y) = (x + dx[direction], y + dy[direction]);
                    var at = (y * stride) + x;
                    if (first[at] < 0)
                    {
                        break;
                    }
                    direction = Take(at, direction);
                }
                loops.Add(Corners(loop));
            }
        }
        return loops;

        int Take(int at, int incoming)
        {
            var (a, b) = (first[at], second[at]);
            int chosen;
            if (b < 0 || incoming < 0)
            {
                chosen = a;
            }
            else
            {
                // Two ways on (a corner shared by diagonal cells): the right turn, as seen from the incoming direction.
                var right = (incoming + 1) % 4;
                chosen = a == right ? a : b == right ? b : a;
            }
            if (chosen == a)
            {
                first[at] = second[at];
                second[at] = -1;
            }
            else
            {
                second[at] = -1;
            }
            return chosen;
        }
    }

    /// <summary>The loop without the points in the middle of straight runs.</summary>
    private static List<(double X, double Y)> Corners(List<(double X, double Y)> loop)
    {
        var corners = new List<(double X, double Y)>();
        for (var i = 0; i < loop.Count; i++)
        {
            var (previous, point, next) = (loop[(i + loop.Count - 1) % loop.Count], loop[i], loop[(i + 1) % loop.Count]);
            var cross = ((point.X - previous.X) * (next.Y - point.Y)) - ((point.Y - previous.Y) * (next.X - point.X));
            if (cross != 0)
            {
                corners.Add(point);
            }
        }
        return corners;
    }

    /// <summary>A closed polygon simplified with Douglas–Peucker to within <paramref name="tolerance"/>.</summary>
    private static List<(double X, double Y)> Simplify(List<(double X, double Y)> points, double tolerance)
    {
        if (tolerance <= 0 || points.Count <= 4)
        {
            return points;
        }
        // Split the loop at its first point and the point farthest from it.
        var far = 0;
        var best = -1.0;
        for (var i = 1; i < points.Count; i++)
        {
            var d = Square(points[i].X - points[0].X) + Square(points[i].Y - points[0].Y);
            if (d > best)
            {
                (best, far) = (d, i);
            }
        }
        var keep = new bool[points.Count];
        keep[0] = keep[far] = true;
        Mark(points, 0, far, tolerance * tolerance, keep);
        Mark(points, far, points.Count, tolerance * tolerance, keep);
        var result = new List<(double X, double Y)>();
        for (var i = 0; i < points.Count; i++)
        {
            if (keep[i])
            {
                result.Add(points[i]);
            }
        }
        return result;
    }

    // Marks the points between from and to (to may be Count: the first point again) that Douglas–Peucker keeps.
    private static void Mark(List<(double X, double Y)> points, int from, int to, double limit, bool[] keep)
    {
        var stack = new Stack<(int From, int To)>();
        stack.Push((from, to));
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            if (b - a < 2)
            {
                continue;
            }
            var (p, q) = (points[a], points[b % points.Count]);
            var (ex, ey) = (q.X - p.X, q.Y - p.Y);
            var length = (ex * ex) + (ey * ey);
            var (index, worst) = (-1, -1.0);
            for (var i = a + 1; i < b; i++)
            {
                var (px, py) = (points[i].X - p.X, points[i].Y - p.Y);
                var d = length == 0 ? (px * px) + (py * py) : Square((px * ey) - (py * ex)) / length;
                if (d > worst)
                {
                    (worst, index) = (d, i);
                }
            }
            if (worst > limit)
            {
                keep[index] = true;
                stack.Push((a, index));
                stack.Push((index, b));
            }
        }
    }

    private static double Square(double value) => value * value;
}
