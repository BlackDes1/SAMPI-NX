# SMAPI-NX turbo build

Compiles the game, SMAPI, the .NET libraries and **all mods installed on your SD card** to native Switch code and
writes a turbo launcher (`smapi_nx.nro`) to the SD card. All of this happens on your PC, from your own files. Don't
share the resulting `smapi_nx.nro`: it contains code compiled from the game.

## One-time setup (Windows)
1. Install WSL with Ubuntu: run `wsl --install -d Ubuntu` in an administrator PowerShell, then restart.
2. In Ubuntu, install devkitPro's Switch toolchain:
   ```
   sudo apt-get install -y wget python3
   wget https://apt.devkitpro.org/install-devkitpro-pacman && chmod +x install-devkitpro-pacman && sudo ./install-devkitpro-pacman
   sudo dkp-pacman -S --noconfirm switch-dev
   ```

## Build (after installing SMAPI-NX and after every mod change)
1. Start the game once with the new mods. SMAPI saves the mods it had to rewrite, so they can be compiled too.
2. Put the SD card in the PC and run `Build-Turbo.cmd E:\switch\smapi-nx`, using your SD card's drive letter.
   It takes about 1–3 minutes.
3. The previous launcher is kept as `smapi_nx.standard.nro`.

Mods added or updated later still work without a rebuild, but they run slower (interpreted) until you build again.
