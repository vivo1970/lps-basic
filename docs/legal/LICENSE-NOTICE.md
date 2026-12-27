# Third-party license notices

Live Photo Show Basic is distributed under the [MIT License](../../LICENSE). Third-party software retains its own terms.

| Component | Where | License |
| --- | --- | --- |
| Kotlin standard library 2.3.10 (JetBrains), with its `org.jetbrains:annotations` dependency | Android APK | [Apache License 2.0](https://github.com/JetBrains/kotlin/tree/v2.3.10/license) |
| Gradle Wrapper 8.13 (`gradle/wrapper/gradle-wrapper.jar`, `gradlew`, `gradlew.bat`) | Source repository, build only | [Apache License 2.0](https://github.com/gradle/gradle/blob/v8.13.0/LICENSE) |

The Windows program uses only components of Windows itself (.NET Framework 4.8, WPF, Windows Imaging Component)
and contains no third-party code. HEIC/HEIF decoding on Windows uses Microsoft's "HEIF Image Extensions" and
"HEVC Video Extensions", installed separately by the user from the Microsoft Store.

Camera Port, the FTP server app used with the Android version, is independent software with its own terms. It is
not part of this project and not distributed with it.

## Distribution notes

Keep this file and the license texts linked above with redistributions of the Android APK. For new builds, check the
actually resolved dependencies (`gradlew :app:dependencies`) and retain their license and attribution files.
