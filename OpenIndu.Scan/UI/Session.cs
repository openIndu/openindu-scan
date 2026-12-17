using OpenIndu.Scan.Core;

namespace OpenIndu.Scan.UI;

/// <summary>当前登录会话。</summary>
public static class Session
{
    public static UserAccount? Current;

    public static string CurrentName => Current?.Username ?? "unknown";

    // M8:角色层级 operator(1) < engineer(2) < admin(3);
    // 未知/空角色按 0 处理,不静默取得任何权限
    public static int RoleLevel => Current?.Role?.Trim().ToLowerInvariant() switch
    {
        "admin" => 3,
        "engineer" => 2,
        "operator" => 1,
        _ => 0,
    };

    public static bool IsEngineerOrAbove => RoleLevel >= 2;
    public static bool IsAdmin => RoleLevel >= 3;
}
