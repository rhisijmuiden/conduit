# Additional permission under section 7 of the GNU AGPL version 3

Conduit is Copyright (C) 2026 Reinder Halewijn and licensed under the GNU Affero General Public License, version 3 only (see [LICENSE](LICENSE)).

If you modify Conduit, or any covered work, by linking or combining it with the Microsoft .NET runtime and Windows Desktop runtime (including `PresentationNative_cor3.dll`, `wpfgfx_cor3.dll`, `vcruntime140_cor3.dll` and `D3DCompiler_47_cor3.dll`), the Microsoft Edge WebView2 Runtime, the Microsoft Authentication Library runtime (`msalruntime.dll`, `msalruntime_x86.dll` and `msalruntime_arm64.dll`), or the Microsoft Remote Desktop ActiveX control that is part of Windows, or with modified versions of those components, containing parts covered by the terms of their Microsoft licenses, the licensors of Conduit grant you additional permission to convey the resulting work. This permission does not cover any other component, and the source code of Conduit and of your changes to it must still be made available under the AGPL.

Why this exists: the installer ships the .NET runtime, and a few of its Windows files come under Microsoft's own terms instead of an open source license. The file for signing in with Windows has an open source license (MIT), but Microsoft does not publish its source code. Without this permission, others could not legally pass on a working build.
