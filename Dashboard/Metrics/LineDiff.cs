namespace Dashboard.Metrics;

public static class LineDiff
{
    private const int MaxEditDistance = 4000;

    public static int? Count(string[] before, string[] after)
    {
        var start = 0;
        var n = before.Length;
        var m = after.Length;
        while (start < n && start < m && before[start] == after[start])
            start++;
        while (n > start && m > start && before[n - 1] == after[m - 1])
        {
            n--;
            m--;
        }
        n -= start;
        m -= start;
        if (n == 0 || m == 0)
            return n + m;
        if (Math.Abs(n - m) > MaxEditDistance)
            return null;

        // Myers: furthest position reached on each diagonal for each insertion/deletion budget.
        var limit = Math.Min(n + m, MaxEditDistance);
        var offset = limit + 1;
        var furthest = new int[2 * limit + 3];
        for (var distance = 0; distance <= limit; distance++)
        {
            for (var diagonal = -distance; diagonal <= distance; diagonal += 2)
            {
                var index = offset + diagonal;
                var x = diagonal == -distance || (diagonal != distance && furthest[index - 1] < furthest[index + 1])
                    ? furthest[index + 1] : furthest[index - 1] + 1;
                var y = x - diagonal;
                while (x < n && y < m && before[start + x] == after[start + y])
                {
                    x++;
                    y++;
                }
                furthest[index] = x;
                if (x >= n && y >= m)
                    return distance;
            }
        }

        return null;
    }
}
