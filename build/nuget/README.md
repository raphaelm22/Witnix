# Packages that are not on nuget.org

`Mavalonia.0.28.1-witnix.1.nupkg` is the Markdown editor of the notes: [Mavalonia](https://github.com/mlidbom/Mavalonia) (Apache-2.0, Magnus Lidbom) with one change of ours, tasks shown as boxes in the editor, offered to its author in [pull request 2](https://github.com/mlidbom/Mavalonia/pull/2).

It is built from commit [`9047a6d`](https://github.com/raphaelm22/Mavalonia/commit/9047a6d313d21a5eeadff6c60ae0079dac2f717b) of our fork, in a clean clone:

```
dotnet pack Mavalonia.Markdown.Controls/Mavalonia.Markdown.Controls.csproj -c Release -p:MinVerVersionOverride=0.28.1-witnix.1 -p:ContinuousIntegrationBuild=true -p:DebugType=none -p:RepositoryUrl=https://github.com/raphaelm22/Mavalonia -o <folder>
```

It is an exception to "at least two weeks old". When a version of the author's has tasks and images in its editor, delete this folder and `nuget.config`, and pin that version instead.
