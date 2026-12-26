# DSTranslator

**English** | [Русский](README.ru.md) | [العربية](README.ar.md)

A BepInEx plugin that lets you add your own languages to DUNGEON SLASHER.

## Installation

1. Download the archive from the latest release on the **Releases** page.
2. Open the game folder. In Steam: right-click DUNGEON SLASHER → **Manage** → **Browse local files**.
3. Extract the **contents** of the archive into the game folder. Replace files if asked.
4. Launch the game. The first launch with BepInEx may take a few minutes.

## Adding your own language

1. In the game folder, open `BepInEx\Translation`. If it does not exist yet, launch the game once or create it yourself.
2. Create a folder named after your language inside **both** `Text` and `Texture`, for example:

   ```
   BepInEx\Translation\Text\Deutsch
   BepInEx\Translation\Texture\Deutsch
   ```

3. Launch the game and play until your character can move. The file `BepInEx\Translation\Text\Deutsch\translation.txt` will be filled with the game's text.
4. Add your translations after the second `=`:

   ```
   key=English_text=translation
   ```

5. Press **F9** in the game to reload the files.

You can then switch to your language at any time using the language drop-down menu in the game settings.

### Translation tips

- Change only the part after the second `=`. Untranslated lines stay in English.
- Keep placeholders such as `{0}` and tags such as `<color=#55CFFF>` as they are.
- `\n` is a line break. Write a literal `=` as `\=`.
- Save the file as UTF-8.
- The folder name is the name shown in the menu. Restart the game after adding a new folder.
- For right-to-left languages, name the folder in the language's own script (`עברית`, `العربية`).
- The game already has English, Korean, Japanese, Chinese, Spanish, Portuguese and Thai. Folders with these names are ignored.
- Extra fonts are included for Cyrillic, Hebrew and Arabic. Other scripts depend on the game's own fonts.
- If there are no language folders, the plugin creates one named `Русский`.

## Replacing textures (optional)

1. Press **F10** to save the textures currently loaded to `BepInEx\Translation\Texture\Dump`.
2. Edit a copy of a PNG and put it in `BepInEx\Translation\Texture\<language>` without renaming it. Keep the same aspect ratio.
3. Press **F9**.

## Settings

`BepInEx\config\local.dstranslator.cfg` is created on first launch.

- `LiveReload`: apply file changes without pressing F9 (off by default).
- `TranslateTextures`: replace textures (on by default).

## Reporting a bug

Press **F8** while the problem is on screen (right-to-left languages only). Attach `BepInEx\Translation\F8_dump.txt` and `BepInEx\LogOutput.log` to your report.

## Building from source

You need the .NET SDK and a copy of the game with BepInEx (IL2CPP) that has been launched at least once.

```
dotnet build src/DSTranslator -c Release -p:GameDir="C:\path\to\DUNGEON SLASHER"
```

Put `DSTranslator.dll` and the `assets\DSTranslator_Fonts` folder into `BepInEx\plugins`.

## Fonts

The font licenses (SIL Open Font License) are in [assets/DSTranslator_Fonts](assets/DSTranslator_Fonts).

## Credits

Author: [faridsama1300-debug](https://github.com/faridsama1300-debug)

Thanks to **chaos4vl** (Discord).
