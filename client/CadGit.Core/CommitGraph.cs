using System;
using System.Collections.Generic;

namespace CadGit.Core;

/// <summary>
/// Đồ thị commit: tổ tiên, generation, merge base (spec/protocol.md §6.7 và §9).
///
/// generation(c) = 0 nếu c không có cha, ngược lại 1 + max(generation(p)).
/// mergeBase(a, b) chọn trong tập tổ tiên chung phần tử có generation lớn nhất;
/// hòa thì chọn hash nhỏ nhất theo thứ tự byte. Không có tổ tiên chung thì null.
/// </summary>
public static class CommitGraph
{
    /// <summary>`generation` của một commit.</summary>
    public static int Generation(string commit, Func<string, IReadOnlyList<string>> parents)
    {
        var memo = new Dictionary<string, int>();
        FillGenerations(commit, Cached(parents), memo);
        return memo[commit];
    }

    /// <summary>
    /// `a` có là tổ tiên của `b` không (spec/protocol.md §9). Không cắt tỉa theo
    /// generation: muốn biết generation thì phải nạp hết tổ tiên, tốn hơn chính
    /// việc duyệt từ `b`.
    /// </summary>
    public static bool IsAncestor(string a, string b, Func<string, IReadOnlyList<string>> parents)
    {
        var seen = new HashSet<string>();
        var stack = new List<string> { b };

        while (stack.Count > 0)
        {
            var hash = stack[stack.Count - 1];
            stack.RemoveAt(stack.Count - 1);
            if (hash == a) return true;
            if (!seen.Add(hash)) continue;
            foreach (var parent in parents(hash)) stack.Add(parent);
        }

        return false;
    }

    /// <summary>Hỏi lại cùng một commit thì không nạp lại: mỗi commit nạp tối đa một lần.</summary>
    private static Func<string, IReadOnlyList<string>> Cached(Func<string, IReadOnlyList<string>> parents)
    {
        var loaded = new Dictionary<string, IReadOnlyList<string>>();
        return hash =>
        {
            if (!loaded.TryGetValue(hash, out var list))
            {
                list = parents(hash);
                loaded[hash] = list;
            }
            return list;
        };
    }

    /// <summary>
    /// Ghi vào `memo` generation của `commit` và mọi tổ tiên chưa có trong đó.
    /// Duyệt bằng stack (không đệ quy).
    /// </summary>
    private static void FillGenerations(
        string commit, Func<string, IReadOnlyList<string>> parents, Dictionary<string, int> memo)
    {
        var stack = new List<string> { commit };

        while (stack.Count > 0)
        {
            var hash = stack[stack.Count - 1];

            if (memo.ContainsKey(hash))
            {
                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            int best = 0;
            bool ready = true;
            foreach (var parent in parents(hash))
            {
                if (!memo.TryGetValue(parent, out var parentGeneration))
                {
                    ready = false;
                    stack.Add(parent);
                }
                else if (parentGeneration + 1 > best)
                {
                    best = parentGeneration + 1;
                }
            }

            if (ready)
            {
                memo[hash] = best;
                stack.RemoveAt(stack.Count - 1);
            }
        }
    }

    /// <summary>Tập mọi tổ tiên của một commit, kể cả chính nó.</summary>
    public static HashSet<string> Ancestors(string commit, Func<string, IReadOnlyList<string>> parents)
    {
        var result = new HashSet<string>();
        var stack = new List<string> { commit };

        while (stack.Count > 0)
        {
            var hash = stack[stack.Count - 1];
            stack.RemoveAt(stack.Count - 1);
            if (!result.Add(hash)) continue;
            foreach (var parent in parents(hash)) stack.Add(parent);
        }

        return result;
    }

    /// <summary>
    /// Tổ tiên chung gần nhất của `a` và `b` (spec/protocol.md §6.7).
    /// Không có tổ tiên chung thì null (dùng snapshot rỗng làm base).
    /// </summary>
    public static string? MergeBase(string a, string b, Func<string, IReadOnlyList<string>> parents)
    {
        var once = Cached(parents);
        var ancestorsA = Ancestors(a, once);
        var ancestorsB = Ancestors(b, once);
        // Dùng chung cho mọi ứng viên: mỗi generation chỉ tính một lần.
        var generations = new Dictionary<string, int>();

        string? best = null;
        int bestGeneration = -1;

        foreach (var hash in ancestorsA)
        {
            if (!ancestorsB.Contains(hash)) continue;
            FillGenerations(hash, once, generations);
            var candidate = generations[hash];
            if (candidate > bestGeneration ||
                (candidate == bestGeneration && best != null && Names.CompareCodePoints(hash, best) < 0))
            {
                best = hash;
                bestGeneration = candidate;
            }
        }

        return best;
    }
}
