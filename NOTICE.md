# Notice

This repository is published for portfolio review only. No license is granted: you may read the source on GitHub, but you may not copy, modify, distribute or deploy it.

This is an anonymized copy of an app that was built for use at an employer. It contains no data of that employer. The tenant ID and client ID were never in the source. All IDs, names and addresses in the tests are synthetic.

## Third-party components

The app uses these packages at run time. They are restored from NuGet at build time and are not stored in this repository.

| Component | License |
|---|---|
| Microsoft.Identity.Client 4.92.0 (MSAL.NET) | MIT |
| Microsoft.Identity.Client.Broker 4.92.0 | MIT |
| System.Text.Json 11.0.0 | MIT |

MSAL Broker pulls in other Microsoft packages, such as Microsoft.Identity.Client.NativeInterop, under their own Microsoft license terms.

Build and test only: MSTest and Microsoft.NETFramework.ReferenceAssemblies. The full dependency tree is in the `packages.lock.json` files.
