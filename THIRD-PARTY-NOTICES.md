# Third-party notices

Ripresa is Apache-2.0. It uses no NuGet packages. The programs it runs when they are
installed (ffmpeg, tesseract, VS Code and the command lines of the products it films) are not
part of it and are not shipped with it.

## npm packages (shipped in the VS Code extension)

The extension is not bundled into one script: these packages are in it unchanged, each in its own
folder under `node_modules` with its license file.

| Package | Version | License | Copyright |
|---|---|---|---|
| vscode-languageclient | 9.0.1 | MIT | Copyright (c) Microsoft Corporation |
| vscode-languageserver-protocol | 3.17.5 | MIT | Copyright (c) Microsoft Corporation |
| vscode-languageserver-types | 3.17.5 | MIT | Copyright (c) Microsoft Corporation |
| vscode-jsonrpc | 8.2.0 | MIT | Copyright (c) Microsoft Corporation |
| minimatch | 5.1.9 | ISC | Copyright (c) 2011-2023 Isaac Z. Schlueter and Contributors |
| semver | 7.8.6 | ISC | Copyright (c) Isaac Z. Schlueter and Contributors |
| brace-expansion | 2.1.8 | MIT | Copyright (c) 2013 Julian Gruber |
| balanced-match | 1.0.2 | MIT | Copyright (c) 2013 Julian Gruber |

The MIT License: Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal in the Software
without restriction, including without limitation the rights to use, copy, modify, merge,
publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to
whom the Software is furnished to do so, subject to the following conditions: The above
copyright notice and this permission notice shall be included in all copies or substantial
portions of the Software. THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR
A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS
IN THE SOFTWARE.

The ISC License: Permission to use, copy, modify, and/or distribute this software for any
purpose with or without fee is hereby granted, provided that the above copyright notice and
this permission notice appear in all copies. THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR
DISCLAIMS ALL WARRANTIES WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR ANY SPECIAL, DIRECT,
INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR
PROFITS, WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF
OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.

TypeScript (Apache-2.0), `@types/node`, `@types/vscode` and `@vscode/vsce` (MIT) build the
extension; they are not shipped.
