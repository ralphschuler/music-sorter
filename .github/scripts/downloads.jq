def asset($name):
  first(.assets[] | select(.name == $name and .state == "uploaded" and .size > 0)
        | {name, url: .browser_download_url}) // null;
select(.draft == false and .prerelease == false)
| {tag: .tag_name, name, assets: {
    windows: asset("music-sorter-windows-x64.zip"),
    macosArm: asset("music-sorter-macos-arm64.zip"),
    linuxX64: asset("music-sorter-linux-x64.tar.gz"),
    linuxArm: asset("music-sorter-linux-arm64.tar.gz")
  }}
| select(.assets.windows and .assets.macosArm)
