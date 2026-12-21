namespace SQLDiff.Api.Providers;

public static class MetadataPrivileges
{
    public static bool HasCompleteMySqlMetadata(IEnumerable<string> statements, string database, bool mariaDb)
    {
        var grants = statements.ToArray();
        // Partial revokes and role expansion need their own qualified privilege evaluator.
        if (grants.Any(g => !g.StartsWith("GRANT ", StringComparison.OrdinalIgnoreCase) || !g.Contains(" ON ", StringComparison.OrdinalIgnoreCase))) return false;
        bool Has(string privilege, bool globalOnly = false) => grants.Any(grant =>
        {
            int on = grant.IndexOf(" ON ", StringComparison.OrdinalIgnoreCase), to = grant.IndexOf(" TO ", StringComparison.OrdinalIgnoreCase);
            if (on < 6 || to < on) return false;
            string scope = grant[(on + 4)..to].Trim();
            if (scope != "*.*" && (globalOnly || scope != "`" + database.Replace("`", "``") + "`.*")) return false;
            var list = grant[6..on].Split(',').Select(p => p.Trim());
            return list.Any(p => p.Equals("ALL PRIVILEGES", StringComparison.OrdinalIgnoreCase) || p.Equals(privilege, StringComparison.OrdinalIgnoreCase));
        });
        return Has("SELECT") && Has("SHOW VIEW") && Has("TRIGGER") && (Has("SELECT", true) || (!mariaDb && Has("SHOW_ROUTINE", true)));
    }
}
