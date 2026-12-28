# Symbolic icons of the Linux apps

Studio and the viewer draw only these icons, named `aun-…`, and never ask the system's icon theme for one: a theme can
lack an icon (Adwaita 50 has none of the `emblem-…` icons, and GTK then draws its "image missing" page), and a Flatpak
or AppImage can carry a different theme. `Icons.Register` adds this folder to GTK's icon search path at startup; as
`-symbolic` files they take the text colour, as the theme's icons do. Files ending in `-rtl` are the right-to-left
forms GTK picks in an Arabic page.

`IconsTests` checks that every icon name the Linux code uses is one of these files.

To add one, copy its `-symbolic.svg` (and any `-rtl`/`-ltr` form) from the Adwaita icon theme as `aun-<name>`.

## Licence

`aun-send` (and its `-rtl` form), `aun-picture-in-picture-symbolic.svg`, `aun-list-drag-handle-symbolic.svg`,
`aun-hourglass-symbolic.svg` and `aun-file-gone-symbolic.svg` are our own drawings.
The other files are unchanged copies of icons from the [Adwaita icon theme](https://gitlab.gnome.org/GNOME/adwaita-icon-theme)
version 46, © the GNOME Project and the Adwaita icon theme authors, licensed under either the GNU Lesser General Public
License version 3 or the Creative Commons Attribution-Share Alike 3.0 United States License
(https://creativecommons.org/licenses/by-sa/3.0/us/).
