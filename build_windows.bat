@echo off
chcp 65001 >nul
setlocal

rem 青瑶 Qingyao —— Windows 打包脚本
rem 需要在装了 .NET SDK 10 的 Windows 上运行；产物：dist\win-x64\Qingyao.exe

set RID=win-x64
set OUT=dist\%RID%

echo ==> 清理旧产物
if exist "%OUT%" rmdir /s /q "%OUT%"

echo ==> dotnet publish (%RID%)
dotnet publish Qingyao.Avalonia.csproj -c Release -r %RID% --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:DebugType=none -o "%OUT%"
if errorlevel 1 goto :fail

echo ==> 复制说明文件
if exist README.md copy /y README.md "%OUT%\README.md" >nul

echo.
echo ==> 完成：%OUT%\Qingyao.exe
echo     双击即可运行；启动器文件夹按 PCL 口径放在 %%USERPROFILE%%\.minecraft（被占用则 %%USERPROFILE%%\QingyaoLauncher）。
goto :eof

:fail
echo.
echo !! 打包失败，请检查上面的输出。
exit /b 1
