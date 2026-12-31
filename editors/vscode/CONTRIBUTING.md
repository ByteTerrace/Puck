# Work on the VS Code extension

Run these in `editors/vscode`.

```sh
npm install
npm run server    # takes the seed of this checkout and the library along
npm run package   # makes puck.vsix
npm test          # syntax coloring, and the server: PUCKC has to be the absolute path of the puckc that is tested
```

`test/extension-host.js` and `test/extension-host-folders.js` run inside VS Code, with `--extensionDevelopmentPath` at
this folder and `--extensionTestsPath` at that file.
