"""Generate the WiX v5 source for a per-user Native AOT installation."""
import sys
import uuid
import xml.etree.ElementTree as ET
from pathlib import Path

root = Path(__file__).resolve().parents[1]
version, source = sys.argv[1:]
preview = int(version.removeprefix("1.0.0-preview."))
release = root / "release" / f"Avalonia-AOT-preview.{preview}"
upgrade = uuid.UUID("74398618-eece-4b8a-ad25-85a3b22b7325")
def guid(key):
    return str(uuid.uuid5(upgrade,key.casefold())).upper()

def node(parent, tag, **attrs):
    return ET.SubElement(parent,tag,attrs)

doc = ET.Element("Wix",xmlns="http://wixtoolset.org/schemas/v4/wxs")
pkg = node(doc,"Package",Name=f"ADesktop48 {version} (MSI)",Manufacturer="Fzxm",
    Language="2052",Codepage="936",Version=f"1.0.{preview}",InstallerVersion="500",
    Scope="perUser",UpgradeCode=str(upgrade),ProductCode=guid("product:"+version))
node(pkg,"SummaryInformation",Description=f"ADesktop48 {version} Windows x64",Codepage="936")
node(pkg,"MajorUpgrade",DowngradeErrorMessage="已安装更新版本的 ADesktop48。")
node(pkg,"MediaTemplate",EmbedCab="yes",CompressionLevel="high")
node(node(pkg,"Property",Id="OSBUILD"),"RegistrySearch",Id="OSBuildNumber",Root="HKLM",Key=r"SOFTWARE\Microsoft\Windows NT\CurrentVersion",Name="CurrentBuildNumber",Type="raw",Bitness="always64")
node(pkg,"Launch",Condition="Installed OR (VersionNT64 AND OSBUILD AND 17763 <= OSBUILD)",
    Message="请在 Windows 10 1809 或更高版本的 64 位系统上安装。")
node(pkg,"Icon",Id="app.ico",SourceFile=str(root/"aot/Desktop48.Avalonia/Assets/icon.ico"))
for key,val in {"ARPPRODUCTICON":"app.ico","ARPURLINFOABOUT":"https://github.com/FzxmSummer/ADesktop48",
                "ARPCONTACT":"Fzxm","ARPNOMODIFY":"1"}.items():
    node(pkg,"Property",Id=key,Value=val)
feature = node(pkg,"Feature",Id="Complete",Title="ADesktop48",Level="1")
base = node(pkg,"StandardDirectory",Id="LocalAppDataFolder")
programs = node(base,"Directory",Id="UserPrograms",Name="Programs")
install = node(programs,"Directory",Id="INSTALLFOLDER",Name="ADesktop48")
# msiexec /f uses the registered path instead of initial command-line overrides.
node(node(pkg,"Property",Id="INSTALLFOLDER",Secure="yes"),"RegistrySearch",Id="PreviousFolder",
     Root="HKCU",Key=r"Software\ADesktop48\Installer",Name="Path",Type="raw",Bitness="always64")
# Stable component identifiers and one HKCU key path per directory. Keep the EXE
# installer's directory, uninstall key and shortcuts outside MSI ownership.
def component(directory,key):
    cid="C"+guid(key).replace("-","")
    c=node(directory,"Component",Id=cid,Guid=guid("component:"+key))
    node(feature,"ComponentRef",Id=cid)
    node(c,"RegistryValue",Root="HKCU",Key=r"Software\ADesktop48\Installer",
        Name=cid,Type="integer",Value="1",KeyPath="yes")
    return c

notes = Path(source).with_name("安装说明.txt")
guide = (root/"installer/安装说明.txt").read_text(encoding="utf-8-sig")
guide = guide.replace("「ADesktop48」","「ADesktop48 (MSI)」",1).replace("请在 Windows 设置的「应用」列表中选择「ADesktop48」。","请在 Windows 设置的「应用」列表中选择带有 (MSI) 的 ADesktop48。")
guide = guide.replace("再运行新版安装包即可覆盖安装。","再运行新版 MSI 即可更新 MSI 版。EXE 版有独立的安装和卸载目录。")
guide = guide.replace("退出程序后重新运行安装包即可修复。","退出程序后在控制面板的程序列表中右键此 MSI 版本并选择「修复」。")
guide = guide.replace("安装程序使用 Inno Setup 制作。https://jrsoftware.org/","安装程序使用 WiX Toolset 制作。https://wixtoolset.org/")
if not notes.exists() or notes.read_text(encoding="utf-8-sig")!=guide:
    notes.write_text(guide,encoding="utf-8-sig")
def visit(folder,wdir):
    rel=folder.relative_to(release).as_posix()
    c=component(wdir,"files:"+rel)
    node(c,"RemoveFolder",On="uninstall")
    if folder==release:
        node(c,"RegistryValue",Root="HKCU",Key=r"Software\ADesktop48\Installer",Name="Path",Type="string",Value="[INSTALLFOLDER]")
        node(c,"RemoveFolder",Id="EmptyPrograms",Directory="UserPrograms",On="uninstall")
        node(c,"File",Source=str(notes),Id="Instructions")
    for path in sorted(folder.iterdir()):
        key=path.relative_to(release).as_posix()
        if path.is_dir():
            sub=node(wdir,"Directory",Id="D"+guid(key).replace("-",""),Name=path.name)
            visit(path,sub)
        else:
            file_id="MainExe" if key=="ADesktop48.exe" else "F"+guid(key).replace("-","")
            node(c,"File",Id=file_id,Source=str(path),Checksum="yes" if path.suffix.lower() in (".exe",".dll") else "no")
visit(release,install)
for location in ("DesktopFolder","ProgramMenuFolder"):
    folder=node(pkg,"StandardDirectory",Id=location)
    c=component(folder,"link:"+location)
    node(c,"Shortcut",Id=location+"Link",Name="ADesktop48 (MSI)",Target="[#MainExe]",
        WorkingDirectory="INSTALLFOLDER",Icon="app.ico",Description="打开 ADesktop48")
# Launch only on interactive installation. Never launch during repair, uninstall or silent deployment.
node(pkg,"CustomAction",Id="LaunchApp",FileRef="MainExe",ExeCommand="",Return="asyncNoWait",Impersonate="yes")
node(node(pkg,"InstallExecuteSequence"),"Custom",Action="LaunchApp",After="InstallFinalize",
     Condition='NOT Installed AND NOT REMOVE AND UILevel >= 5 AND NOT WIX_UPGRADE_DETECTED')
ET.indent(doc)
ET.ElementTree(doc).write(source,encoding="utf-8",xml_declaration=True)
