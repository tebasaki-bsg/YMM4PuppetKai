using System;
using System.Collections.Generic;
using System.Numerics;

namespace PuppetKai.Core;

/// <summary>
/// 重なりの領域（v1.1.0）：三角形を描く順番。後に描いた三角形が手前に出る。
/// 三角形ごとに、変形前の重心が入っている領域を調べ（領域の縁は網目の辺になっているので、三角形は領域の内か外のどちらか）、
/// 入っている領域のうち「手前の度合い」が一番大きいもの（同じ値なら後から作った領域）の値で並べる。
/// どの領域にも入っていない三角形は度合い 0 で、どの領域よりも先に描く（同じ 0 なら領域のほうが手前）。
/// </summary>
public static class DrawOrder
{
    public const int MaxRegions = 32;

    /// <summary>三角形ごとに、入っている領域の印（ビット i が領域 i）。領域は閉じた折れ線（巻き数が 0 でなければ内側）。</summary>
    public static uint[] RegionMasks(PuppetMesh mesh, IReadOnlyList<Vector2[]> regions)
    {
        int nt = mesh.TriangleCount;
        var masks = new uint[nt];
        int nr = Math.Min(regions.Count, MaxRegions);
        if (nr == 0) return masks;
        var boxes = new (float MinX, float MinY, float MaxX, float MaxY)[nr];
        for (int r = 0; r < nr; r++)
        {
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (var p in regions[r]) { x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y); x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y); }
            boxes[r] = (x0, y0, x1, y1);
        }
        for (int t = 0; t < nt; t++)
        {
            var c = (mesh.Rest[mesh.Triangles[3 * t]] + mesh.Rest[mesh.Triangles[3 * t + 1]] + mesh.Rest[mesh.Triangles[3 * t + 2]]) / 3f;
            uint m = 0;
            for (int r = 0; r < nr; r++)
            {
                var b = boxes[r];
                if (c.X < b.MinX || c.X > b.MaxX || c.Y < b.MinY || c.Y > b.MaxY) continue;
                if (WindingNumber(regions[r], c) != 0) m |= 1u << r;
            }
            masks[t] = m;
        }
        return masks;
    }

    /// <summary>
    /// 描く順番（三角形の番号の並び）。depth[i] は領域 i の「手前の度合い」（無効な領域は NaN にすると数えない）。
    /// 同じ順位の三角形は元の順番のまま（安定）。どの三角形も領域に入っていなければ null（並べ替え不要）。
    /// </summary>
    public static int[]? Order(uint[] masks, IReadOnlyList<double> depth)
    {
        int nt = masks.Length;
        bool any = false;
        var keyDepth = new double[nt];
        var keyRegion = new int[nt];
        for (int t = 0; t < nt; t++)
        {
            double bestD = 0; int bestR = -1;
            uint m = masks[t];
            while (m != 0)
            {
                int r = BitOperations.TrailingZeroCount(m);
                m &= m - 1;
                if (r >= depth.Count || double.IsNaN(depth[r])) continue;
                double d = depth[r];
                if (bestR < 0 || d > bestD || (d == bestD && r > bestR)) { bestD = d; bestR = r; }
            }
            keyDepth[t] = bestD;
            keyRegion[t] = bestR;
            if (bestR >= 0) any = true;
        }
        if (!any) return null;
        var order = new int[nt];
        for (int t = 0; t < nt; t++) order[t] = t;
        Array.Sort(order, (a, b) =>
        {
            int c = keyDepth[a].CompareTo(keyDepth[b]);
            if (c != 0) return c;
            c = keyRegion[a].CompareTo(keyRegion[b]);
            return c != 0 ? c : a.CompareTo(b);
        });
        return order;
    }

    /// <summary>巻き数（0 以外なら内側。自分と交差した輪で、囲まれた所はすべて内側）。</summary>
    public static int WindingNumber(IReadOnlyList<Vector2> pts, Vector2 p)
    {
        int n = pts.Count;
        if (n < 3) return 0;
        int wn = 0;
        for (int i = 0; i < n; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % n];
            double cross = (b.X - (double)a.X) * (p.Y - (double)a.Y) - (p.X - (double)a.X) * (b.Y - (double)a.Y);
            if (a.Y <= p.Y) { if (b.Y > p.Y && cross > 0) wn++; }
            else { if (b.Y <= p.Y && cross < 0) wn--; }
        }
        return wn;
    }
}

/// <summary>
/// 重なりの領域を作る途中の状態（編集キャンバスでクリックして点を置く）。領域切り抜き（YMM4AreaCut）の RegionDrawer と同じ決まり：
/// 点が 3 つ以上あって最初の点を押したら閉じる。最大の点の数を置いたら自動で閉じる。ダブルクリックでも閉じる。
/// </summary>
public sealed class RegionDrawer
{
    public const int MinPoints = 3;
    readonly List<Vector2> points = new();
    readonly int maxPoints;

    public RegionDrawer(int maxPoints) { this.maxPoints = Math.Max(MinPoints, maxPoints); }

    public IReadOnlyList<Vector2> Points => points;

    /// <summary>閉じて領域になった点の一覧（閉じるまでは null）。</summary>
    public IReadOnlyList<Vector2>? Closed { get; private set; }

    public enum Result { Added, Closed, Ignored }

    /// <summary>1回のクリック。p は画像の px（0.1px に丸める）、firstPointTolerance は「最初の点を押した」とみなす距離（画像の px）。</summary>
    public Result Click(Vector2 p, double firstPointTolerance)
    {
        if (Closed != null) return Result.Ignored;
        p = new Vector2(MathF.Round(p.X * 10) / 10, MathF.Round(p.Y * 10) / 10);
        if (points.Count > 0 && Vector2.Distance(p, points[0]) <= firstPointTolerance)
        {
            if (points.Count >= MinPoints) return Close();
            return Result.Ignored; // 3 点未満のうちは閉じない（最初の点に重ねて置くこともしない）
        }
        points.Add(p);
        if (points.Count >= maxPoints) return Close();
        return Result.Added;
    }

    /// <summary>ダブルクリック。WPF では1回目のクリックが先に届いて点が置かれているので、点を足さずに閉じるだけ（重なった点は除く）。</summary>
    public Result DoubleClick()
    {
        if (Closed != null) return Result.Ignored;
        while (points.Count >= 2 && Vector2.DistanceSquared(points[^1], points[^2]) < 1e-9f) points.RemoveAt(points.Count - 1);
        if (points.Count < MinPoints) return Result.Ignored;
        return Close();
    }

    Result Close()
    {
        Closed = points.ToArray();
        return Result.Closed;
    }
}
