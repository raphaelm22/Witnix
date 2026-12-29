# Packages that are not on nuget.org

`Mavalonia.0.43.0.nupkg` is the Markdown editor of the notes: [Mavalonia](https://github.com/mlidbom/Mavalonia) (Apache-2.0, Magnus Lidbom), as its author publishes it. The versions with tasks and images in the editor are only on the author's own feed, `https://nuget.compze.net/index.json`; nuget.org stops at 0.14.3. The file is kept here so that a build does not depend on that feed.

It comes from <https://nuget.compze.net/flatcontainer/mavalonia/0.43.0/mavalonia.0.43.0.nupkg>, unchanged. SHA-256:

```
6495f1ce64fe5c5e4e0279d4136d59ef3ef8f26e93335193c692e9872ddda0ef
```

It is an exception to "at least two weeks old". When nuget.org has this version or a later one, delete this folder and `nuget.config`, and pin that version instead.
