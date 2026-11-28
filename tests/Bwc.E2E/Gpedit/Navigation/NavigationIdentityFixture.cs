using System.Xml.Linq;
using Bwc.Gpo.Store;

namespace Bwc.E2E.Gpedit.Navigation;

/// <summary>The private templates and sandbox policy entries used by the same-caption navigation E2E.</summary>
internal static class NavigationIdentityFixture
{
    internal static void UseTemplates(GpeditSandbox sandbox)
    {
        sandbox.UseTemplatesWithBadCases();

        string oraclePath = Path.Combine(sandbox.TemplateRoot, "BwcOracle.admx");
        XDocument oracle = XDocument.Load(oraclePath, LoadOptions.PreserveWhitespace);
        XElement oracleRoot = oracle.Root ?? throw new InvalidDataException($"The BWC Oracle template has no root element: {oraclePath}.");
        XNamespace ns = oracleRoot.Name.Namespace;
        XElement oracleCategories = oracleRoot.Element(ns + "categories") ?? throw new InvalidDataException("The BWC Oracle template has no categories element.");
        XElement oraclePolicies = oracleRoot.Element(ns + "policies") ?? throw new InvalidDataException("The BWC Oracle template has no policies element.");
        oracleCategories.Add(
            new XElement(ns + "category",
                new XAttribute("name", "NavigationIdentity"),
                new XAttribute("displayName", "$(string.Cat_NavigationIdentity)"),
                new XAttribute("explainText", "$(string.Cat_NavigationAlpha_Help)"),
                new XElement(ns + "parentCategory", new XAttribute("ref", "bwcbase:BwcOracle"))),
            new XElement(ns + "category",
                new XAttribute("name", "NavigationAlphaBranch"),
                new XAttribute("displayName", "$(string.Cat_NavigationAlphaBranch)"),
                new XElement(ns + "parentCategory", new XAttribute("ref", "NavigationIdentity"))));
        oraclePolicies.Add(
            NavigationPolicy(ns, "Pol_Navigation_AlphaDirectOne", "$(string.Pol_Navigation_AlphaDirectOne)", "NavAlphaDirectOne", "NavigationIdentity"),
            NavigationPolicy(ns, "Pol_Navigation_AlphaDirectTwo", "$(string.Pol_Navigation_AlphaDirectTwo)", "NavAlphaDirectTwo", "NavigationIdentity"),
            NavigationPolicy(ns, "Pol_Navigation_AlphaBranch", "$(string.Pol_Navigation_AlphaBranch)", "NavAlphaBranch", "NavigationAlphaBranch"));
        oracle.Save(oraclePath, SaveOptions.DisableFormatting);

        string oracleAdmlPath = Path.Combine(sandbox.TemplateRoot, "en-US", "BwcOracle.adml");
        XDocument oracleAdml = XDocument.Load(oracleAdmlPath, LoadOptions.PreserveWhitespace);
        XElement oracleAdmlRoot = oracleAdml.Root ?? throw new InvalidDataException($"The BWC Oracle language template has no root element: {oracleAdmlPath}.");
        XElement oracleStrings = oracleAdmlRoot.Element(ns + "resources")?.Element(ns + "stringTable")
            ?? throw new InvalidDataException("The BWC Oracle language template has no string table.");
        oracleStrings.Add(
            new XElement(ns + "string", new XAttribute("id", "Cat_NavigationIdentity"), "Navigation identity"),
            new XElement(ns + "string", new XAttribute("id", "Cat_NavigationAlpha_Help"), "Alpha category identity help."),
            new XElement(ns + "string", new XAttribute("id", "Cat_NavigationAlphaBranch"), "Alpha branch"),
            new XElement(ns + "string", new XAttribute("id", "Pol_Navigation_AlphaDirectOne"), "Alpha identity direct one"),
            new XElement(ns + "string", new XAttribute("id", "Pol_Navigation_AlphaDirectTwo"), "Alpha identity direct two"),
            new XElement(ns + "string", new XAttribute("id", "Pol_Navigation_AlphaBranch"), "Alpha identity branch"));
        oracleAdml.Save(oracleAdmlPath, SaveOptions.DisableFormatting);

        string navigationAdmx = Path.Combine(sandbox.TemplateRoot, "BwcNavigation.admx");
        var navigation = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(ns + "policyDefinitions",
                new XAttribute("revision", "1.0"),
                new XAttribute("schemaVersion", "1.0"),
                new XElement(ns + "policyNamespaces",
                    new XElement(ns + "target", new XAttribute("prefix", "bwcnavigation"), new XAttribute("namespace", "BWC.Policies.Navigation")),
                    new XElement(ns + "using", new XAttribute("prefix", "bwcbase"), new XAttribute("namespace", "BWC.Policies.OracleBase"))),
                new XElement(ns + "resources", new XAttribute("minRequiredRevision", "1.0")),
                new XElement(ns + "categories",
                    new XElement(ns + "category",
                        new XAttribute("name", "NavigationIdentity"),
                        new XAttribute("displayName", "$(string.Cat_NavigationIdentity)"),
                        new XAttribute("explainText", "$(string.Cat_NavigationBeta_Help)"),
                        new XElement(ns + "parentCategory", new XAttribute("ref", "bwcbase:BwcOracle"))),
                    new XElement(ns + "category",
                        new XAttribute("name", "NavigationBetaBranch"),
                        new XAttribute("displayName", "$(string.Cat_NavigationBetaBranch)"),
                        new XElement(ns + "parentCategory", new XAttribute("ref", "bwcnavigation:NavigationIdentity")))),
                new XElement(ns + "policies",
                    NavigationPolicy(ns, "Pol_Navigation_BetaDirectOne", "$(string.Pol_Navigation_BetaDirectOne)", "NavBetaDirectOne", "bwcnavigation:NavigationIdentity"),
                    NavigationPolicy(ns, "Pol_Navigation_BetaDirectTwo", "$(string.Pol_Navigation_BetaDirectTwo)", "NavBetaDirectTwo", "bwcnavigation:NavigationIdentity"),
                    NavigationPolicy(ns, "Pol_Navigation_BetaBranch", "$(string.Pol_Navigation_BetaBranch)", "NavBetaBranch", "bwcnavigation:NavigationBetaBranch"))));
        navigation.Save(navigationAdmx, SaveOptions.DisableFormatting);

        string languageDirectory = Path.Combine(sandbox.TemplateRoot, "en-US");
        Directory.CreateDirectory(languageDirectory);
        var navigationAdml = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(ns + "policyDefinitionResources",
                new XAttribute("revision", "1.0"),
                new XAttribute("schemaVersion", "1.0"),
                new XElement(ns + "displayName", "Navigation identity fixture"),
                new XElement(ns + "description", "Navigation identity E2E categories."),
                new XElement(ns + "resources",
                    new XElement(ns + "stringTable",
                        new XElement(ns + "string", new XAttribute("id", "Cat_NavigationIdentity"), "Navigation identity"),
                        new XElement(ns + "string", new XAttribute("id", "Cat_NavigationBeta_Help"), "Beta category identity help."),
                        new XElement(ns + "string", new XAttribute("id", "Cat_NavigationBetaBranch"), "Beta branch"),
                        new XElement(ns + "string", new XAttribute("id", "Pol_Navigation_BetaDirectOne"), "Beta identity direct one"),
                        new XElement(ns + "string", new XAttribute("id", "Pol_Navigation_BetaDirectTwo"), "Beta identity direct two"),
                        new XElement(ns + "string", new XAttribute("id", "Pol_Navigation_BetaBranch"), "Beta identity branch")))));
        navigationAdml.Save(Path.Combine(languageDirectory, "BwcNavigation.adml"), SaveOptions.DisableFormatting);
    }

    internal static void SeedPolicies(GpeditSandbox sandbox) =>
        sandbox.WritePolicyFile(GpoSide.Machine,
        [
            ("MachineFlag", 1u), ("BothFlag", 1u), ("ModeNumber", 9u),
            ("NavAlphaDirectOne", 1u), ("NavAlphaDirectTwo", 1u), ("NavAlphaBranch", 1u),
            ("NavBetaDirectOne", 1u), ("NavBetaDirectTwo", 1u), ("NavBetaBranch", 1u),
        ]);

    private static XElement NavigationPolicy(XNamespace ns, string name, string displayName, string valueName, string categoryRef) =>
        new(ns + "policy",
            new XAttribute("name", name),
            new XAttribute("class", "Machine"),
            new XAttribute("displayName", displayName),
            new XAttribute("key", GpeditSandbox.BasicsKey),
            new XAttribute("valueName", valueName),
            new XElement(ns + "parentCategory", new XAttribute("ref", categoryRef)),
            new XElement(ns + "supportedOn", new XAttribute("ref", "bwcbase:SUPPORTED_BwcAny")));
}
