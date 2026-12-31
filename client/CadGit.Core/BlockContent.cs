using System;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace CadGit.Core;

/// <summary>Một định nghĩa khối đang có trong bản vẽ, theo mắt của <see cref="BlockContent.Choose"/>.</summary>
public sealed class ExistingBlock
{
    /// <summary>Tên thật trong bản vẽ, nguyên chữ hoa/thường và đuôi `$cg…` nếu có.</summary>
    public string Name { get; }

    /// <summary>Khóa nội dung (<see cref="BlockContent.Key"/>); null khi nội dung không ghi được thành object.</summary>
    public string? ContentKey { get; }

    /// <summary>False khi định nghĩa chỉ nhận tỉ lệ đều mà lần chèn cần ghi có tỉ lệ không đều.</summary>
    public bool UsableForScale { get; }

    public ExistingBlock(string name, string? contentKey, bool usableForScale = true)
    {
        Name = name;
        ContentKey = contentKey;
        UsableForScale = usableForScale;
    }
}

/// <summary>Định nghĩa khối mà lần chèn phải trỏ tới.</summary>
public sealed class BlockChoice
{
    /// <summary>True: dùng lại định nghĩa đang có tên `Name`. False: tạo mới với tên `Name`.</summary>
    public bool Reuse { get; }

    public string Name { get; }

    private BlockChoice(bool reuse, string name)
    {
        Reuse = reuse;
        Name = name;
    }

    internal static BlockChoice Existing(ExistingBlock block) => new BlockChoice(true, block.Name);

    internal static BlockChoice Create(string name) => new BlockChoice(false, name);
}

/// <summary>
/// Nội dung của một định nghĩa khối và cách chọn định nghĩa khi ghi ra bản vẽ
/// (spec/format.md §6.1). Bên ghi không bao giờ sửa nội dung một định nghĩa đang có.
/// </summary>
public static class BlockContent
{
    /// <summary>JSON chuẩn hóa của `{"base","parts"}`; cả hai đã lượng tử, `parts` đã sắp, `base` luôn ghi.</summary>
    public static string Key(JArray baseQ, JArray partsQ)
        => CanonicalJson.Canonicalize(new JObject { ["base"] = baseQ, ["parts"] = partsQ });

    /// <summary>
    /// Khóa nội dung từ `geom` dạng working tree (số thực). Chỉ đọc `base` và `parts`, nên
    /// dùng được cho cả lần chèn cần ghi lẫn định nghĩa vừa đọc từ bản vẽ.
    /// </summary>
    public static string KeyOf(JObject wtGeom)
        => Key(EntityConverter.BlockBase(wtGeom["base"]),
            EntityConverter.BlockParts(Entities.RequireArray(wtGeom["parts"], "geom.parts")));

    /// <summary>Số tên biến thể của một nội dung: SHA-256 có 8 đoạn 8 ký tự hex.</summary>
    public const int VariantCount = 8;

    /// <summary>
    /// Tên biến thể: `name` + `$cg` + đoạn thứ `attempt` (8 ký tự hex) của SHA-256 trên khóa nội dung.
    /// </summary>
    /// <param name="attempt">Từ 0 tới <see cref="VariantCount"/> − 1.</param>
    public static string Suffixed(string name, string key, int attempt = 0)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
        var suffix = new StringBuilder(8);
        for (int i = attempt * 4; i < attempt * 4 + 4; i++) suffix.Append(hash[i].ToString("x2"));
        return name + "$cg" + suffix;
    }

    /// <summary>
    /// Chọn định nghĩa theo ba bước của spec/format.md §6.1.
    /// </summary>
    /// <param name="name">Tên khối trong blob (đã gấp chữ).</param>
    /// <param name="key">Khóa nội dung cần ghi.</param>
    /// <param name="find">
    /// Tìm định nghĩa theo tên, đúng cách bản vẽ so tên. AutoCAD coi `Đ` và `đ` là một còn
    /// cadgit thì không, nên định nghĩa tìm thấy có thể mang tên khác: khi đó tên coi như đã bị chiếm.
    /// </param>
    /// <exception cref="CoreException">`invalid_snapshot` khi cả tám tên biến thể đã có mà không dùng lại được.</exception>
    public static BlockChoice Choose(string name, string key, Func<string, ExistingBlock?> find)
    {
        var plain = find(name);
        if (plain != null && Matches(plain, name, key)) return BlockChoice.Existing(plain);

        // Tìm bản dùng lại được trong mọi tên trước khi tạo mới.
        string? free = null;
        ExistingBlock? first = null;
        for (int attempt = 0; attempt < VariantCount; attempt++)
        {
            var variantName = Suffixed(name, key, attempt);
            var variant = find(variantName);
            if (variant == null) free ??= variantName;
            else if (Matches(variant, name, key)) return BlockChoice.Existing(variant);
            else first ??= variant;
        }

        if (plain == null) return BlockChoice.Create(name);
        if (free != null) return BlockChoice.Create(free);
        throw TreeErrors.InvalidSnapshot(
            "không tạo được định nghĩa khối \"" + name + "\": tên \"" + first!.Name
            + "\" và các tên biến thể khác đều đã có trong bản vẽ với nội dung hoặc kiểu tỉ lệ khác");
    }

    private static bool Matches(ExistingBlock block, string name, string key)
        => block.UsableForScale
            && string.Equals(block.ContentKey, key, StringComparison.Ordinal)
            && string.Equals(EntityConverter.FoldedName(Names.StripBlockSuffix(block.Name)), name, StringComparison.Ordinal);
}
