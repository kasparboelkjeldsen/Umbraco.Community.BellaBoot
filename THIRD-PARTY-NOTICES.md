# Third-party notices

BellaBoot itself is MIT licensed. It builds on the following Umbraco work, also MIT licensed.

## Umbraco CMS MCP server (`@umbraco-cms/mcp-dev`)

https://github.com/umbraco/Umbraco-CMS-MCP-Dev

`bellaboot drive tool` runs this package. BellaBoot does not contain or redistribute it: it is installed
from npm, unmodified and with its own license file, on the user's machine. Sites scaffolded with
`.mcp.json` run the same package through `npx`.

## Umbraco CMS Management API description

https://github.com/umbraco/Umbraco-CMS

BellaBoot embeds a copy of the Management API's OpenAPI document (used by `bellaboot drive ops`/`call`).

## License text

MIT License

Copyright (c) 2025-present Umbraco (Umbraco CMS MCP server)
Copyright (c) 2013-present Umbraco (Umbraco CMS)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
