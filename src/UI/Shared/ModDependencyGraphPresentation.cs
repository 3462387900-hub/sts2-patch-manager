namespace SpirePatch;

internal static class ModDependencyGraphPresentation
{
    internal static string Status(ModDependencyStatus status) => status switch
    {
        ModDependencyStatus.Satisfied => "已满足",
        ModDependencyStatus.Missing => "前置未安装",
        ModDependencyStatus.DisabledPrerequisite => "前置已停用",
        ModDependencyStatus.Duplicate => "ID 重复",
        ModDependencyStatus.VersionMismatch => "版本不符",
        ModDependencyStatus.VersionUnknown => "版本无法核对",
        ModDependencyStatus.InvalidConstraint => "版本约束无效",
        _ => "未知状态"
    };
}
