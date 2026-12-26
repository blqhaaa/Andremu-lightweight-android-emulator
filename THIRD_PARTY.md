# Distribution inventory

ANDREMU source, its icon and its original app code use the repository MIT license. The Windows portable build contains the .NET app host, application assembly, andremu_core.dll, runtime metadata and project documentation. The installer embeds that payload. There are no external NuGet libraries in the native projects.

| Component | Origin and license | Treatment |
| --- | --- | --- |
| .NET 8 SDK 8.0.424 and .NET app host | [dotnet/runtime MIT](https://github.com/dotnet/runtime/blob/v8.0.30/LICENSE.TXT) and [notices](https://github.com/dotnet/runtime/blob/v8.0.30/THIRD-PARTY-NOTICES.TXT) | SDK is a build tool. The generated Windows app host is distributed. See notice below. |
| Rust standard library, linked into andremu_core.dll | [rust-lang/rust, MIT or Apache 2.0](https://github.com/rust-lang/rust/blob/master/COPYRIGHT) | Compiler is a build tool. Used under MIT. No other crates. |
| .NET 8 Desktop Runtime and WinForms | [WinForms MIT](https://github.com/dotnet/winforms/blob/main/LICENSE.TXT), runtime notices above | Installed separately. Runtime assemblies are excluded. |
| Windows APIs, Shell and Windows Hypervisor Platform | Windows platform components | Used on the host. No Windows redistribution. |
| Android SDK command-line tools build 13114758, emulator, platform-tools, system images | [Android SDK agreement](https://developer.android.com/studio/terms), individual SDK package licenses | Acquired by the user. No SDK binaries or images in releases. Runtime revisions depend on the selected stable repository. |
| Android Emulator QEMU, ADB, AOSP | [AOSP licenses](https://source.android.com/docs/setup/about/licenses), including Apache 2.0, GPL and package-specific terms | Launched as separate programs. No guest or modified QEMU binary redistributed. Review each artifact's source and notice obligations before distribution. |
| JDK 17+ | User's selected JDK distribution and its terms | External. Development host used Microsoft OpenJDK 21. |
| Optional Electron 33.4.11, electron-builder 25.1.8 | [Electron MIT](https://github.com/electron/electron/blob/v33.4.11/LICENSE), Chromium third-party notices, [builder MIT](https://github.com/electron-userland/electron-builder/blob/master/LICENSE) | Development companion only. Exact transitive versions and license fields in package-lock.json. No bundled Node modules, Electron or Chromium in the native build. Preserve supplied notices and review versions before distributing a companion. |

## .NET Foundation MIT notice

Copyright (c) .NET Foundation and Contributors

The Rust standard library is used under the same terms. Copyright (c) The Rust Project Contributors

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
