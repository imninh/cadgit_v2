using Xunit;

namespace CadGit.Dxf.Tests;

/// <summary>
/// Các test CLI đổi biến môi trường tiến trình (`CADGIT_HOME`, `CADGIT_WT`)
/// nên phải chạy nối tiếp nhau: gom chung một collection, tắt song song.
/// </summary>
[CollectionDefinition("cli-env", DisableParallelization = true)]
public class CliEnvCollection
{
}
