# Third-party notices

thesqlodatamcp is licensed under the [Apache License 2.0](LICENSE). The release archives and container image also
contain the third-party components below, each under its own license. The list is generated from the resolved
NuGet graph by `eng/third-party-notices.py`; a stale file fails `eng/verify-third-party-notices.sh`. The copyright column
is the line the package declares in its metadata (empty when it declares none); license terms are the SPDX license
named in each row, with the full text of packages that ship their own license file in appendix A.

## Components that are not NuGet packages

- **SQLite** — Public domain — <https://www.sqlite.org/copyright.html>. The SQLite database engine is in the public domain. It reaches the gateway through SQLitePCLRaw (`SQLitePCLRaw.lib.e_sqlite3`, Apache-2.0).
- **.NET runtime and ASP.NET Core shared framework** — MIT — <https://github.com/dotnet/runtime/blob/main/LICENSE.TXT>. Self-contained artifacts bundle the .NET and ASP.NET Core runtimes; their own third-party notices are in the `THIRD-PARTY-NOTICES.TXT` of the `Microsoft.NETCore.App.Runtime` and `Microsoft.AspNetCore.App.Runtime` packages and are shipped next to this file as `DOTNET-RUNTIME-THIRD-PARTY-NOTICES.TXT` and `ASPNETCORE-RUNTIME-THIRD-PARTY-NOTICES.TXT` in the release archives.

## NuGet packages shipped in the published output

| Package | Version | License | Copyright | Project |
| --- | --- | --- | --- | --- |
| Azure.Core | 1.50.0 | MIT | © Microsoft Corporation. All rights reserved. | <https://github.com/Azure/azure-sdk-for-net/blob/Azure.Core_1.50.0/sdk/core/Azure.Core/README.md> |
| Azure.Identity | 1.17.1 | MIT | © Microsoft Corporation. All rights reserved. | <https://github.com/Azure/azure-sdk-for-net/blob/Azure.Identity_1.17.1/sdk/identity/Azure.Identity/README.md> |
| Humanizer.Core | 2.14.1 | MIT | Copyright (c) .NET Foundation and Contributors | <https://github.com/Humanizr/Humanizer> |
| Json.More.Net | 2.1.1 | MIT |  | <https://github.com/json-everything/json-everything> |
| JsonPointer.Net | 5.3.1 | MIT |  | <https://github.com/json-everything/json-everything> |
| JsonSchema.Net | 7.4.0 | MIT |  | <https://github.com/json-everything/json-everything> |
| Markdig | 0.45.0 | BSD-2-Clause | Alexandre Mutel | <https://github.com/xoofx/markdig> |
| Microsoft.AspNetCore.OData | 9.7.1 | MIT | © Microsoft Corporation. All rights reserved. | <http://github.com/OData/AspNetCoreOData> |
| Microsoft.Bcl.AsyncInterfaces | 8.0.0 | MIT | © Microsoft Corporation. All rights reserved. | <https://dot.net/> |
| Microsoft.Bcl.Cryptography | 10.0.16 | MIT | © Microsoft Corporation. All rights reserved. | <https://dot.net/> |
| Microsoft.Data.SqlClient | 6.1.8 | MIT | © Microsoft Corporation. All rights reserved. | <https://aka.ms/sqlclientproject> |
| Microsoft.Data.SqlClient.SNI.runtime | 6.0.3 | license file of the package, reproduced in appendix A (Microsoft.Data.SqlClient.SNI.runtime) | © Microsoft Corporation. All rights reserved. | <https://aka.ms/sqlclientproject> |
| Microsoft.Data.Sqlite.Core | 10.0.16 | MIT | © Microsoft Corporation. All rights reserved. | <https://docs.microsoft.com/dotnet/standard/data/sqlite/> |
| Microsoft.EntityFrameworkCore | 10.0.16 | MIT | © Microsoft Corporation. All rights reserved. | <https://docs.microsoft.com/ef/core/> |
| Microsoft.EntityFrameworkCore.Abstractions | 10.0.16 | MIT | © Microsoft Corporation. All rights reserved. | <https://docs.microsoft.com/ef/core/> |
| Microsoft.EntityFrameworkCore.Relational | 10.0.16 | MIT | © Microsoft Corporation. All rights reserved. | <https://docs.microsoft.com/ef/core/> |
| Microsoft.EntityFrameworkCore.Sqlite | 10.0.16 | MIT | © Microsoft Corporation. All rights reserved. | <https://docs.microsoft.com/ef/core/> |
| Microsoft.EntityFrameworkCore.Sqlite.Core | 10.0.16 | MIT | © Microsoft Corporation. All rights reserved. | <https://docs.microsoft.com/ef/core/> |
| Microsoft.Extensions.AI.Abstractions | 10.5.2 | MIT | © Microsoft Corporation. All rights reserved. | <https://dot.net/> |
| Microsoft.Extensions.DependencyModel | 10.0.16 | MIT | © Microsoft Corporation. All rights reserved. | <https://dot.net/> |
| Microsoft.Identity.Client | 4.84.2 | MIT | © Microsoft Corporation. All rights reserved. | <https://go.microsoft.com/fwlink/?linkid=844761> |
| Microsoft.Identity.Client.Broker | 4.84.2 | MIT | © Microsoft Corporation. All rights reserved. | <https://go.microsoft.com/fwlink/?linkid=844761> |
| Microsoft.Identity.Client.Extensions.Msal | 4.78.0 | MIT | © Microsoft Corporation. All rights reserved. | <https://go.microsoft.com/fwlink/?linkid=844761> |
| Microsoft.Identity.Client.NativeInterop | 0.20.6 | license file of the package, reproduced in appendix A (Microsoft.Identity.Client.NativeInterop) | © Microsoft Corporation. All rights reserved. | <https://office.visualstudio.com/_git/OneAuth> |
| Microsoft.IdentityModel.Abstractions | 8.23.0 | MIT | © Microsoft Corporation. All rights reserved. | <https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet> |
| Microsoft.IdentityModel.JsonWebTokens | 8.23.0 | MIT | © Microsoft Corporation. All rights reserved. | <https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet> |
| Microsoft.IdentityModel.Logging | 8.23.0 | MIT | © Microsoft Corporation. All rights reserved. | <https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet> |
| Microsoft.IdentityModel.Protocols | 8.23.0 | MIT | © Microsoft Corporation. All rights reserved. | <https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet> |
| Microsoft.IdentityModel.Protocols.OpenIdConnect | 7.7.1 | MIT | © Microsoft Corporation. All rights reserved. | <https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet> |
| Microsoft.IdentityModel.Tokens | 8.23.0 | MIT | © Microsoft Corporation. All rights reserved. | <https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet> |
| Microsoft.OData.Core | 8.4.4 | MIT | © Microsoft Corporation. All rights reserved. | <http://odata.github.io/> |
| Microsoft.OData.Edm | 8.4.4 | MIT | © Microsoft Corporation. All rights reserved. | <http://odata.github.io/> |
| Microsoft.OData.ModelBuilder | 2.0.0 | MIT | © Microsoft Corporation. All rights reserved. | <http://github.com/OData/ModelBuilder> |
| Microsoft.Spatial | 8.4.4 | MIT | © Microsoft Corporation. All rights reserved. | <http://odata.github.io/> |
| Microsoft.SqlServer.Server | 1.0.0 | MIT | © Microsoft Corporation. All rights reserved. | <https://aka.ms/sqlclientproject> |
| ModelContextProtocol | 1.4.2 | Apache-2.0 | © Model Context Protocol a Series of LF Projects, LLC. | <https://csharp.sdk.modelcontextprotocol.io/> |
| ModelContextProtocol.AspNetCore | 1.4.2 | Apache-2.0 | © Model Context Protocol a Series of LF Projects, LLC. | <https://csharp.sdk.modelcontextprotocol.io/> |
| ModelContextProtocol.Core | 1.4.2 | Apache-2.0 | © Model Context Protocol a Series of LF Projects, LLC. | <https://csharp.sdk.modelcontextprotocol.io/> |
| OpenIddict.Abstractions | 7.10.1 | Apache-2.0 | © Kévin Chalet. All rights reserved. | <https://openiddict.com/> |
| OpenIddict.Core | 7.10.1 | Apache-2.0 | © Kévin Chalet. All rights reserved. | <https://openiddict.com/> |
| OpenIddict.EntityFrameworkCore | 7.10.1 | Apache-2.0 | © Kévin Chalet. All rights reserved. | <https://openiddict.com/> |
| OpenIddict.EntityFrameworkCore.Models | 7.10.1 | Apache-2.0 | © Kévin Chalet. All rights reserved. | <https://openiddict.com/> |
| OpenIddict.Server | 7.10.1 | Apache-2.0 | © Kévin Chalet. All rights reserved. | <https://openiddict.com/> |
| OpenIddict.Server.AspNetCore | 7.10.1 | Apache-2.0 | © Kévin Chalet. All rights reserved. | <https://openiddict.com/> |
| OpenIddict.Validation | 7.10.1 | Apache-2.0 | © Kévin Chalet. All rights reserved. | <https://openiddict.com/> |
| OpenIddict.Validation.AspNetCore | 7.10.1 | Apache-2.0 | © Kévin Chalet. All rights reserved. | <https://openiddict.com/> |
| OpenIddict.Validation.ServerIntegration | 7.10.1 | Apache-2.0 | © Kévin Chalet. All rights reserved. | <https://openiddict.com/> |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.14 | Apache-2.0 | Copyright 2014-2024 SourceGear, LLC | <https://github.com/ericsink/SQLitePCL.raw> |
| SQLitePCLRaw.core | 2.1.14 | Apache-2.0 | Copyright 2014-2024 SourceGear, LLC | <https://github.com/ericsink/SQLitePCL.raw> |
| SQLitePCLRaw.lib.e_sqlite3 | 2.1.14 | Apache-2.0 | Copyright 2014-2024 SourceGear, LLC | <https://github.com/ericsink/SQLitePCL.raw> |
| SQLitePCLRaw.provider.e_sqlite3 | 2.1.14 | Apache-2.0 | Copyright 2014-2024 SourceGear, LLC | <https://github.com/ericsink/SQLitePCL.raw> |
| System.ClientModel | 1.8.0 | MIT | © Microsoft Corporation. All rights reserved. | <https://github.com/Azure/azure-sdk-for-net/blob/System.ClientModel_1.8.0/sdk/core/System.ClientModel/README.md> |
| System.ComponentModel.Annotations | 4.6.0 | https://github.com/dotnet/corefx/blob/master/LICENSE.TXT | © Microsoft Corporation. All rights reserved. | <https://github.com/dotnet/corefx> |
| System.Configuration.ConfigurationManager | 9.0.21 | MIT | © Microsoft Corporation. All rights reserved. | <https://dot.net/> |
| System.IdentityModel.Tokens.Jwt | 7.7.1 | MIT | © Microsoft Corporation. All rights reserved. | <https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet> |
| System.Memory.Data | 8.0.1 | MIT | © Microsoft Corporation. All rights reserved. | <https://dot.net/> |
| System.Security.Cryptography.Pkcs | 9.0.21 | MIT | © Microsoft Corporation. All rights reserved. | <https://dot.net/> |
| System.Security.Cryptography.ProtectedData | 9.0.21 | MIT | © Microsoft Corporation. All rights reserved. | <https://dot.net/> |
| YamlDotNet | 18.1.2 | MIT | Copyright (c) Antoine Aubry and contributors | <https://github.com/aaubry/YamlDotNet/wiki> |

## Appendix A: license texts shipped inside packages

These packages carry their terms as a license file rather than an SPDX expression. The texts are
reproduced unmodified; the owner reviews them before each release.

### Microsoft.Data.SqlClient.SNI.runtime 6.0.3

```text
MICROSOFT SOFTWARE LICENSE TERMS

MICROSOFT.DATA.SQLCLIENT.SNI LIBRARY

These license terms are an agreement between you and Microsoft Corporation (or based on where you live, one of its affiliates). They apply to the software named above. The terms also apply to any Microsoft services or updates for the software, except to the extent those have different terms.

IF YOU COMPLY WITH THESE LICENSE TERMS, YOU HAVE THE RIGHTS BELOW.

1.  INSTALLATION AND USE RIGHTS.
    You may install and use any number of copies of the software to develop and test your applications. 
2.  THIRD PARTY COMPONENTS. The software may include third party components with separate legal notices or governed by other agreements, as may be described in the ThirdPartyNotices file(s) accompanying the software.
3.  ADDITIONAL LICENSING REQUIREMENTS AND/OR USE RIGHTS.
    a. DISTRIBUTABLE CODE.  The software is comprised of Distributable Code. "Distributable Code" is code that you are permitted to distribute in applications you develop if you comply with the terms below.
       i. Right to Use and Distribute.
          * You may copy and distribute the object code form of the software.
          * Third Party Distribution. You may permit distributors of your applications to copy and distribute the Distributable Code as part of those applications.
      ii. Distribution Requirements. For any Distributable Code you distribute, you must
          * use the Distributable Code in your applications and not as a standalone distribution;
          * require distributors and external end users to agree to terms that protect it at least as much as this agreement; and
          * indemnify, defend, and hold harmless Microsoft from any claims, including attorneys' fees, related to the distribution or use of your applications, except to the extent that any claim is based solely on the unmodified Distributable Code.
     iii. Distribution Restrictions. You may not
          * use Microsoft's trademarks in your applications' names or in a way that suggests your applications come from or are endorsed by Microsoft; or
          * modify or distribute the source code of any Distributable Code so that any part of it becomes subject to an Excluded License. An "Excluded License" is one that requires, as a condition of use, modification or distribution of code, that (i) it be disclosed or distributed in source code form; or (ii) others have the right to modify it.
4.  DATA.
    a. Data Collection. Some features in the software may enable collection of data from users of your applications that access or use the software. If you use these features to enable data collection in your applications, you must comply with applicable law, including getting any required user consent, and maintain a prominent privacy policy that accurately informs users about how you use, collect, and share their data. You agree to comply with all applicable provisions of the Microsoft Privacy Statement at [https://go.microsoft.com/fwlink/?LinkId=521839].
5.  SCOPE OF LICENSE. The software is licensed, not sold. This agreement only gives you some rights to use the software. Microsoft reserves all other rights. Unless applicable law gives you more rights despite this limitation, you may use the software only as expressly permitted in this agreement. In doing so, you must comply with any technical limitations in the software that only allow you to use it in certain ways. You may not
    * work around any technical limitations in the software;
    * reverse engineer, decompile or disassemble the software, or otherwise attempt to derive the source code for the software, except and to the extent required by third party licensing terms governing use of certain open source components that may be included in the software;
    * remove, minimize, block or modify any notices of Microsoft or its suppliers in the software;
    * use the software in any way that is against the law; or
    * share, publish, rent or lease the software, provide the software as a stand-alone offering for others to use, or transfer the software or this agreement to any third party.
6.  EXPORT RESTRICTIONS. You must comply with all domestic and international export laws and regulations that apply to the software, which include restrictions on destinations, end users, and end use. For further information on export restrictions, visit www.microsoft.com/exporting.  
7.  SUPPORT SERVICES. Because this software is "as is," we may not provide support services for it.
8.  ENTIRE AGREEMENT. This agreement, and the terms for supplements, updates, Internet-based services and support services that you use, are the entire agreement for the software and support services.
9.  APPLICABLE LAW.  If you acquired the software in the United States, Washington law applies to interpretation of and claims for breach of this agreement, and the laws of the state where you live apply to all other claims. If you acquired the software in any other country, its laws apply.
10. CONSUMER RIGHTS; REGIONAL VARIATIONS. This agreement describes certain legal rights. You may have other rights, including consumer rights, under the laws of your state or country. Separate and apart from your relationship with Microsoft, you may also have rights with respect to the party from which you acquired the software. This agreement does not change those other rights if the laws of your state or country do not permit it to do so. For example, if you acquired the software in one of the below regions, or mandatory country law applies, then the following provisions apply to you:
    a) Australia. You have statutory guarantees under the Australian Consumer Law and nothing in this agreement is intended to affect those rights.
    b) Canada. If you acquired this software in Canada, you may stop receiving updates by turning off the automatic update feature, disconnecting your device from the Internet (if and when you re-connect to the Internet, however, the software will resume checking for and installing updates), or uninstalling the software. The product documentation, if any, may also specify how to turn off updates for your specific device or software.
    c) Germany and Austria.
       (i) Warranty. The software will perform substantially as described in any Microsoft materials that accompany it. However, Microsoft gives no contractual guarantee in relation to the software.
       (ii) Limitation of Liability. In case of intentional conduct, gross negligence, claims based on the Product Liability Act, as well as in case of death or personal or physical injury, Microsoft is liable according to the statutory law.
    Subject to the foregoing clause (ii), Microsoft will only be liable for slight negligence if Microsoft is in breach of such material contractual obligations, the fulfillment of which facilitate the due performance of this agreement, the breach of which would endanger the purpose of this agreement and the compliance with which a party may constantly trust in (so-called "cardinal obligations"). In other cases of slight negligence, Microsoft will not be liable for slight negligence
11. DISCLAIMER OF WARRANTY. THE SOFTWARE IS LICENSED "AS-IS." YOU BEAR THE RISK OF USING IT. MICROSOFT GIVES NO EXPRESS WARRANTIES, GUARANTEES OR CONDITIONS. TO THE EXTENT PERMITTED UNDER YOUR LOCAL LAWS, MICROSOFT EXCLUDES THE IMPLIED WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NON-INFRINGEMENT.
12. LIMITATION ON AND EXCLUSION OF REMEDIES AND DAMAGES. YOU CAN RECOVER FROM MICROSOFT AND ITS SUPPLIERS ONLY DIRECT DAMAGES UP TO U.S. $5.00. YOU CANNOT RECOVER ANY OTHER DAMAGES, INCLUDING CONSEQUENTIAL, LOST PROFITS, SPECIAL, INDIRECT OR INCIDENTAL DAMAGES.
    This limitation applies to (a) anything related to the software, services, content (including code) on third party Internet sites, or third party applications; and (b) claims for breach of contract, breach of warranty, guarantee or condition, strict liability, negligence, or other tort to the extent permitted by applicable law.
    It also applies even if Microsoft knew or should have known about the possibility of the damages. The above limitation or exclusion may not apply to you because your state or country may not allow the exclusion or limitation of incidental, consequential or other damages.
```

### Microsoft.Identity.Client.NativeInterop 0.20.6

```text
MICROSOFT SOFTWARE LICENSE TERMS

IF YOU LIVE IN (OR ARE A BUSINESS WITH A PRINCIPAL PLACE OF BUSINESS IN) THE UNITED
STATES, PLEASE READ THE “BINDING ARBITRATION AND CLASS ACTION WAIVER” SECTION
BELOW. IT AFFECTS HOW DISPUTES ARE RESOLVED.
These license terms are an agreement between you and Microsoft Corporation (or one of its affiliates). They
apply to the software named above and any Microsoft services or software updates (except to the extent such
services or updates are accompanied by new or additional terms, in which case those different terms apply
prospectively and do not alter your or Microsoft’s rights relating to pre-updated software or services). IF YOU
COMPLY WITH THESE LICENSE TERMS, YOU HAVE THE RIGHTS BELOW. BY USING THE SOFTWARE, YOU
ACCEPT THESE TERMS.

1. INSTALLATION AND USE RIGHTS.
a) General. You may install and use any number of copies of the software.
b) Work or School Accounts. You can sign into the software with a work or school email address. If

you do, you agree that the owner of the domain associated with your email address may control and
administer your account, and access and process your data, including the contents of your
communications and files. You further agree that your use of the software may be subject to: i) your
organization’s guidelines and policies regarding the use of the software; and ii) the agreements
Microsoft has with you or your organization, and in such case these terms may not apply. If you
already have a Microsoft account and you use a separate work or school email address to access the
software, you may be prompted to update the email address associated with your Microsoft account to
continue accessing the software.

c) Third Party Components. The software may include third party components with separate legal
notices or governed by other agreements, as may be described in the ThirdPartyNotices file(s)
accompanying the software.

d) Microsoft Services Agreement. Some features of the software provide access to, or rely on, online
services. The use of those services (but not the software) is governed by the separate terms and
privacy policies in the Microsoft Services Agreement at
https://go.microsoft.com/fwlink/?linkid=398923. Please read them. The services may not be available
in all regions.

2. DATA.

a) Data Collection. The software may collect information about you and your use of the software, and

send that to Microsoft. Microsoft may use this information to provide services and improve our
products and services. You may opt-out of many of these scenarios, but not all, as described in the
product documentation. There are also some features in the software that may enable you to collect
data from users of your applications. If you use these features to enable data collection in your
applications, you must comply with applicable law, including providing appropriate notices to users of
your applications. You can learn more about data collection and use in the help documentation and
the privacy statement at https://aka.ms/privacy. Your use of the software operates as your consent to
these practices.

b) Processing of Personal Data. To the extent Microsoft is a processor or subprocessor of personal

data in connection with the software, Microsoft makes the commitments in the European Union
General Data Protection Regulation Terms of the Online Services Terms to all customers effective May
25, 2018, at https://docs.microsoft.com/en-us/legal/gdpr.

3. SCOPE OF LICENSE. The software is licensed, not sold. Microsoft reserves all other rights. Unless
applicable law gives you more rights despite this limitation, you will not (and have no right to):

a) work around any technical limitations in the software that only allow you to use it in certain ways;
b) reverse engineer, decompile or disassemble the software, or otherwise attempt to derive the source
code for the software, except and to the extent required by third party licensing terms governing use
of certain open source components that may be included in the software;
c) remove, minimize, block, or modify any notices of Microsoft or its suppliers in the software;
d) use the software in any way that is against the law or to create or propagate malware; or
e) share, publish, distribute, or lease the software, provide the software as a stand-alone offering for
others to use, or transfer the software or this agreement to any third party.

4. EXPORT RESTRICTIONS. You must comply with all domestic and international export laws and

regulations that apply to the software, which include restrictions on destinations, end users, and end use.
For further information on export restrictions, visit https://aka.ms/exporting.

5. SUPPORT SERVICES. Microsoft is not obligated under this agreement to provide any support services for
the software. Any support provided is “as is”, “with all faults”, and without warranty of any kind.

6. UPDATES. The software may periodically check for updates, and download and install them for you. You

may obtain updates only from Microsoft or authorized sources. Microsoft may need to update your system
to provide you with updates. You agree to receive these automatic updates without any additional notice.
Updates may not include or support all existing software features, services, or peripheral devices.

7. BINDING ARBITRATION AND CLASS ACTION WAIVER. This Section applies if you live in (or, if
a business, your principal place of business is in) the United States. If you and Microsoft have a
dispute, you and Microsoft agree to try for 60 days to resolve it informally. If you and Microsoft can’t, you
and Microsoft agree to binding individual arbitration before the American Arbitration
Association under the Federal Arbitration Act (“FAA”), and not to sue in court in front of a judge or
jury. Instead, a neutral arbitrator will decide. Class action lawsuits, class-wide arbitrations, private
attorney-general actions, and any other proceeding where someone acts in a representative
capacity are not allowed; nor is combining individual proceedings without the consent of all
parties. The complete Arbitration Agreement contains more terms and is at https://aka.ms/arbagreement-4. You and Microsoft agree to these terms.

8. ENTIRE AGREEMENT. This agreement, and any other terms Microsoft may provide for supplements,
updates, or third-party applications, is the entire agreement for the software.

9. APPLICABLE LAW AND PLACE TO RESOLVE DISPUTES. If you acquired the software in the United

States or Canada, the laws of the state or province where you live (or, if a business, where your principal
place of business is located) govern the interpretation of this agreement, claims for its breach, and all
other claims (including consumer protection, unfair competition, and tort claims), regardless of conflict of
laws principles, except that the FAA governs everything related to arbitration. If you acquired the software
in any other country, its laws apply, except that the FAA governs everything related to arbitration. If U.S.
federal jurisdiction exists, you and Microsoft consent to exclusive jurisdiction and venue in the federal court
in King County, Washington for all disputes heard in court (excluding arbitration). If not, you and Microsoft
consent to exclusive jurisdiction and venue in the Superior Court of King County, Washington for all
disputes heard in court (excluding arbitration).

10. CONSUMER RIGHTS; REGIONAL VARIATIONS. This agreement describes certain legal rights. You
may have other rights, including consumer rights, under the laws of your state, province, or country.
Separate and apart from your relationship with Microsoft, you may also have rights with respect to the
party from which you acquired the software. This agreement does not change those other rights if the
laws of your state, province, or country do not permit it to do so. For example, if you acquired the
software in one of the below regions, or mandatory country law applies, then the following provisions
apply to you:

a) Australia. You have statutory guarantees under the Australian Consumer Law and nothing in this
agreement is intended to affect those rights.
b) Canada. If you acquired this software in Canada, you may stop receiving updates by turning off the
automatic update feature, disconnecting your device from the Internet (if and when you re-connect to
the Internet, however, the software will resume checking for and installing updates), or uninstalling
the software. The product documentation, if any, may also specify how to turn off updates for your
specific device or software.
c) Germany and Austria.
i.

Warranty. The properly licensed software will perform substantially as described in any Microsoft
materials that accompany the software. However, Microsoft gives no contractual guarantee in
relation to the licensed software.

ii. Limitation of Liability. In case of intentional conduct, gross negligence, claims based on the
Product Liability Act, as well as, in case of death or personal or physical injury, Microsoft is liable
according to the statutory law.
Subject to the foregoing clause ii., Microsoft will only be liable for slight negligence if Microsoft is in
breach of such material contractual obligations, the fulfillment of which facilitate the due performance
of this agreement, the breach of which would endanger the purpose of this agreement and the
compliance with which a party may constantly trust in (so-called "cardinal obligations"). In other cases
of slight negligence, Microsoft will not be liable for slight negligence.

11. DISCLAIMER OF WARRANTY. THE SOFTWARE IS LICENSED “AS IS.” YOU BEAR THE RISK OF

USING IT. MICROSOFT GIVES NO EXPRESS WARRANTIES, GUARANTEES, OR CONDITIONS.
TO THE EXTENT PERMITTED UNDER APPLICABLE LAWS, MICROSOFT EXCLUDES ALL IMPLIED
WARRANTIES, INCLUDING MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE, AND
NON-INFRINGEMENT.

12. LIMITATION ON AND EXCLUSION OF DAMAGES. IF YOU HAVE ANY BASIS FOR RECOVERING

DAMAGES DESPITE THE PRECEDING DISCLAIMER OF WARRANTY, YOU CAN RECOVER FROM
MICROSOFT AND ITS SUPPLIERS ONLY DIRECT DAMAGES UP TO U.S. $5.00. YOU CANNOT
RECOVER ANY OTHER DAMAGES, INCLUDING CONSEQUENTIAL, LOST PROFITS, SPECIAL,
INDIRECT OR INCIDENTAL DAMAGES.
This limitation applies to (a) anything related to the software, services, content (including
code) on third party Internet sites, or third party applications; and (b) claims for breach of
contract, warranty, guarantee, or condition; strict liability, negligence, or other tort; or any
other claim; in each case to the extent permitted by applicable law.
It also applies even if Microsoft knew or should have known about the possibility of the
damages. The above limitation or exclusion may not apply to you because your state,
province, or country may not allow the exclusion or limitation of incidental, consequential, or
other damages.

Please note: As this software is distributed in Canada, some of the clauses in this agreement are
provided below in French.
Remarque: Ce logiciel étant distribué au Canada, certaines des clauses dans ce contrat sont
fournies ci-dessous en français.
EXONÉRATION DE GARANTIE. Le logiciel visé par une licence est offert « tel quel ». Toute
utilisation de ce logiciel est à votre seule risque et péril. Microsoft n’accorde aucune autre
garantie expresse. Vous pouvez bénéficier de droits additionnels en vertu du droit local sur la
protection des consommateurs, que ce contrat ne peut modifier. La ou elles sont permises par le
droit locale, les garanties implicites de qualité marchande, d’adéquation à un usage particulier et
d’absence de contrefaçon sont exclues.

LIMITATION DES DOMMAGES-INTÉRÊTS ET EXCLUSION DE RESPONSABILITÉ POUR LES
DOMMAGES. Vous pouvez obtenir de Microsoft et de ses fournisseurs une indemnisation en cas de
dommages directs uniquement à hauteur de 5,00 $ US. Vous ne pouvez prétendre à aucune
indemnisation pour les autres dommages, y compris les dommages spéciaux, indirects ou
accessoires et pertes de bénéfices.
Cette limitation concerne:
•

tout ce qui est relié au logiciel, aux services ou au contenu (y compris le code) figurant sur
des sites Internet tiers ou dans des programmes tiers; et

•

les réclamations au titre de violation de contrat ou de garantie, ou au titre de responsabilité
stricte, de négligence ou d’une autre faute dans la limite autorisée par la loi en vigueur.

Elle s’applique également, même si Microsoft connaissait ou devrait connaître l’éventualité d’un
tel dommage. Si votre pays n’autorise pas l’exclusion ou la limitation de responsabilité pour les
dommages indirects, accessoires ou de quelque nature que ce soit, il se peut que la limitation ou
l’exclusion ci-dessus ne s’appliquera pas à votre égard.
EFFET JURIDIQUE. Le présent contrat décrit certains droits juridiques. Vous pourriez avoir
d’autres droits prévus par les lois de votre pays. Le présent contrat ne modifie pas les droits que
vous confèrent les lois de votre pays si celles-ci ne le permettent pas.
```
