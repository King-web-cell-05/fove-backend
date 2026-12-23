namespace fove_backend.Services.Places;

public static class NigerianStates
{
    public const string Capital = "FCT Abuja";

    private static readonly string[] All =
    [
        "Abia", "Adamawa", "Akwa Ibom", "Anambra", "Bauchi", "Bayelsa", "Benue", "Borno",
        "Cross River", "Delta", "Ebonyi", "Edo", "Ekiti", "Enugu", Capital, "Gombe", "Imo",
        "Jigawa", "Kaduna", "Kano", "Katsina", "Kebbi", "Kogi", "Kwara", "Lagos", "Nasarawa",
        "Niger", "Ogun", "Ondo", "Osun", "Oyo", "Plateau", "Rivers", "Sokoto", "Taraba",
        "Yobe", "Zamfara"
    ];

    /// <summary>One spelling for each state, or null when the text is not a state.</summary>
    public static string? Find(string? text)
    {
        var name = text?.Trim() ?? "";
        if (name.Contains("Capital Territory", StringComparison.OrdinalIgnoreCase))
        {
            return Capital;
        }

        if (name.EndsWith(" State", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^" State".Length].TrimEnd();
        }

        return Array.Find(All, state => state.Equals(name, StringComparison.OrdinalIgnoreCase));
    }
}
