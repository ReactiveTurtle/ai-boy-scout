# Third-party components

The host uses McMaster.NETCore.Plugins 2.0.0 (Copyright Nate McMaster and
contributors), Apache-2.0: https://github.com/natemcmaster/DotNetCorePlugins.
The host's NuGet package retains its license metadata; the Apache-2.0 text is
available at https://www.apache.org/licenses/LICENSE-2.0.txt.

Independently bundled UI uses Lit 3.3.1, lit-element, lit-html and reactive-element
(Google LLC and contributors), BSD-3-Clause. Each package includes the applicable
license files in `licenses/`, and the bundle retains dependency legal comments.

Black text tooltips use Floating UI DOM 1.8.0 with core 1.8.0 and utils 0.2.12
(Floating UI contributors), MIT: https://github.com/floating-ui/floating-ui.
Their MIT license files are included in the prepared package's `licenses/` directory.

The changes viewer also bundles diff 9.0.0 (BSD-3-Clause), lowlight 3.3.0 (MIT),
highlight.js 11.11.1 (BSD-3-Clause), and devlop (MIT).
Their dependency license files are included in the package's `licenses/` directory.
The development dialogue and inline review replies use the already installed marked Markdown lexer (MIT) through their shared safe Lit-node renderer, never raw HTML. Its license is included as well.
No license here changes the source project's own license or grants a sandbox.
