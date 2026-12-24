namespace Ripresa.Core;

// Storyboard templates: nobody should start from a blank file. Each
// template is a check-clean storyboard with the shape of its genre —
// hook first, one claim per scene, promise at the end — and placeholders
// in <angle brackets> for the product-specific parts.

public static class Templates
{
    public static IReadOnlyDictionary<string, string> All { get; } =
        new Dictionary<string, string>
    {
        ["readme-loop"] = """
            # README loop: 30 seconds, silent, closes on the title.
            film my-product-readme
              title "<Product>"
              audience "<who this is for>"
              promise "<the one sentence the viewer takes home>"
              format readme-loop 16:9 30s silent max10MB
              format social 9:16 22s silent
              seed 42

            scene hook 6s
              claim "<the product doing its best thing>"
              do vscode.open "demo/<input>"
              show grid
              caption "<short hook>"
              expect rows > 1000
              camera wide then push grid

            scene core 8s
              claim "<the main claim>"
              do copy "demo/<artifact>" to "demo/"
              show preview
              caption "<core in a few words>"
              expect check passes
              camera push preview

            scene detail 8s
              except social
              claim "<the detail that convinces>"
              do edit cell "<name>" row 1 to "<value>"
              show preview
              caption "<detail>"
              expect recalculated < total
              camera hold preview

            scene closing 8s
              claim "<promise restated>"
              show title
              caption "<Product>"
              expect title visible
              camera hold title
            """,
        ["feature"] = """
            # Feature introduction: 45 seconds, narrated 16:9.
            film my-product-feature
              title "<Product> <feature>"
              audience "<who this is for>"
              promise "<what the feature lets you do>"
              format youtube 16:9 45s
              seed 42

            scene problem 8s
              claim "<the pain, shown not told>"
              do vscode.open "demo/<before>"
              show editor
              caption "<the pain>"
              voice "<narration: the problem in one breath>"
              expect rows > 0
              camera wide

            scene feature 12s
              claim "<the feature working>"
              do vscode.command "<product>.<command>"
              show preview
              caption "<the feature>"
              voice "<narration: what just happened>"
              expect check passes
              camera push preview

            scene proof 12s
              claim "<the measurable difference>"
              do terminal.run "<command that shows the number>"
              show terminal
              caption "<the number>"
              voice "<narration: the evidence>"
              expect text "ok" visible
              camera hold terminal

            scene closing 13s
              claim "<promise restated>"
              show title
              caption "<Product>"
              voice "<narration: where to get it>"
              expect title visible
              camera hold title
            """,
        ["changelog"] = """
            # Changelog: what changed, before and after, 30 seconds silent.
            film my-product-changelog
              title "<Product> <version>"
              audience "existing users"
              promise "<the headline change>"
              format readme-loop 16:9 30s silent max10MB
              seed 42

            scene before 8s
              claim "<how it was>"
              do vscode.open "demo/<before>"
              show editor
              caption "Before"
              expect rows > 0
              camera wide

            scene after 10s
              claim "<how it is now>"
              do vscode.open "demo/<after>"
              show preview
              caption "After"
              expect check passes
              camera push preview

            scene closing 12s
              claim "<version and where>"
              show title
              caption "<Product> <version>"
              expect title visible
              camera hold title
            """,
    };
}
