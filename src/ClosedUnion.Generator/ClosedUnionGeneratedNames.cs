namespace Macaron.Union;

internal static class ClosedUnionGeneratedNames
{
    public const string SwitchMethodName = "Switch";
    public const string MatchMethodName = "Match";
    public const string StateParameterName = "state";

    public static string GetCamelCaseName(string name)
    {
        if (name.Length == 0)
        {
            return name;
        }

        if (!char.IsUpper(name[0]))
        {
            var firstCharacter = char.ToLowerInvariant(name[0]);
            return firstCharacter == name[0] ? name : firstCharacter + name[1..];
        }

        var prefixLength = 1;

        while (prefixLength < name.Length && char.IsUpper(name[prefixLength]))
        {
            prefixLength++;
        }

        if (prefixLength > 1 && prefixLength < name.Length && char.IsLower(name[prefixLength]))
        {
            // URLValue의 V처럼 뒤에 소문자가 이어지는 마지막 대문자는 다음 단어에 속한다.
            prefixLength -= 1;
        }

        return name[..prefixLength].ToLowerInvariant() + name[prefixLength..];
    }
}
