Linux builds only. `build-linux.sh` copies `Microsoft.Xrm.Sdk.dll` and `Microsoft.Crm.Sdk.Proxy.dll` here from the
"Referenced Assemblies" folder of https://github.com/MscrmTools/XrmToolBox. They are not committed and not shipped.
Windows builds get the SDK from NuGet through XrmToolBoxPackage.
