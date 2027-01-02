# Changelog

## [2.29.5](https://github.com/sondresjolyst/garge-api/compare/v2.29.4...v2.29.5) (2027-01-02)


### Dependencies

* **nuget:** bump SjolystInnovation.AppKit.AdminStats to 2.0.2 ([#657](https://github.com/sondresjolyst/garge-api/issues/657)) ([f8b92f2](https://github.com/sondresjolyst/garge-api/commit/f8b92f26f09fb69c8c2176fa58c5a8816e2101ff))

## [2.29.4](https://github.com/sondresjolyst/garge-api/compare/v2.29.3...v2.29.4) (2027-01-02)


### Bug Fixes

* **prices:** fetch electricity prices on one instance at a time ([#655](https://github.com/sondresjolyst/garge-api/issues/655)) ([fd1f769](https://github.com/sondresjolyst/garge-api/commit/fd1f7690caf26035ab0f114f441859b37f76f87b))

## [2.29.3](https://github.com/sondresjolyst/garge-api/compare/v2.29.2...v2.29.3) (2027-01-02)


### Dependencies

* **nuget:** bump SjolystInnovation.AppKit.Hosting to 2.0.3 ([#653](https://github.com/sondresjolyst/garge-api/issues/653)) ([bcbcc1b](https://github.com/sondresjolyst/garge-api/commit/bcbcc1be4f71de98c8a5de1df36b7aedcd002c8a))

## [2.29.2](https://github.com/sondresjolyst/garge-api/compare/v2.29.1...v2.29.2) (2027-01-01)


### Bug Fixes

* **jobs:** run charge, price change, sensor and battery jobs on one instance at a time ([#649](https://github.com/sondresjolyst/garge-api/issues/649)) ([45df87f](https://github.com/sondresjolyst/garge-api/commit/45df87f06e9a3022ce0dcfe5fe85d5d2d009bc80))
* **seed:** create triggers and role permissions under an advisory lock ([#646](https://github.com/sondresjolyst/garge-api/issues/646)) ([05030c3](https://github.com/sondresjolyst/garge-api/commit/05030c3a2f2161a86f8d097b29b5c3fa3ff182db))
* **subscriptions:** tell the admins about a charge once across restarts ([#648](https://github.com/sondresjolyst/garge-api/issues/648)) ([0af4812](https://github.com/sondresjolyst/garge-api/commit/0af4812ff615b006f479ce27dfe29167dcc95636))

## [2.29.1](https://github.com/sondresjolyst/garge-api/compare/v2.29.0...v2.29.1) (2027-01-01)


### Bug Fixes

* **deps:** update appkit hosting to 2.0.2 ([#642](https://github.com/sondresjolyst/garge-api/issues/642)) ([2593cdb](https://github.com/sondresjolyst/garge-api/commit/2593cdb4d2599ab6965e087fb0b02c15c7bd79e9))

## [2.29.0](https://github.com/sondresjolyst/garge-api/compare/v2.28.0...v2.29.0) (2026-12-31)


### Features

* **consent:** log cookie consent choices and store marketing tool ids ([#639](https://github.com/sondresjolyst/garge-api/issues/639)) ([28bd05e](https://github.com/sondresjolyst/garge-api/commit/28bd05e3cbd6149aae42f331b1849a927bff9cc1))

## [2.28.0](https://github.com/sondresjolyst/garge-api/compare/v2.27.0...v2.28.0) (2026-12-28)


### Features

* **settings:** store the company country ([#638](https://github.com/sondresjolyst/garge-api/issues/638)) ([78ad161](https://github.com/sondresjolyst/garge-api/commit/78ad16100e3694fd76613b8719cdea3b0671b023))


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet from 5cc5fe8 to 7307feb ([e569e57](https://github.com/sondresjolyst/garge-api/commit/e569e570ef5ef40f22e7c61271ff75c7dda4a180))
* **docker:** update mcr.microsoft.com/dotnet/sdk from 2a66030 to d50f6bd ([e569e57](https://github.com/sondresjolyst/garge-api/commit/e569e570ef5ef40f22e7c61271ff75c7dda4a180))
* **nuget:** update Mapster from 10.0.14 to 10.0.15 ([d5e9429](https://github.com/sondresjolyst/garge-api/commit/d5e9429d1b417477a1e47cc936ddec6755bbc1ec))
* **nuget:** update Mapster.DependencyInjection from 10.0.14 to 10.0.15 ([d5e9429](https://github.com/sondresjolyst/garge-api/commit/d5e9429d1b417477a1e47cc936ddec6755bbc1ec))
* **nuget:** update SjolystInnovation.AppKit.SiteSettings from 2.1.0 to 2.2.0 ([e94196f](https://github.com/sondresjolyst/garge-api/commit/e94196f10fe7baf4b9989eb62f5cb5ed25d6bc2d))

## [2.27.0](https://github.com/sondresjolyst/garge-api/compare/v2.26.1...v2.27.0) (2026-12-24)


### Features

* **shop:** send order, invoice and subscription emails from a background worker ([#631](https://github.com/sondresjolyst/garge-api/issues/631)) ([9cdee64](https://github.com/sondresjolyst/garge-api/commit/9cdee64b9908ac1634b05f4e60c962d2083e6807)), closes [#525](https://github.com/sondresjolyst/garge-api/issues/525)

## [2.26.1](https://github.com/sondresjolyst/garge-api/compare/v2.26.0...v2.26.1) (2026-12-24)


### Bug Fixes

* **account:** erase personal data left after account deletion ([#625](https://github.com/sondresjolyst/garge-api/issues/625)) ([4139798](https://github.com/sondresjolyst/garge-api/commit/4139798751d6a49ff0e932ecd7b6c64b3e7132b6)), closes [#534](https://github.com/sondresjolyst/garge-api/issues/534)
* **invoice:** only make the PDF of an invoice that has none ([#629](https://github.com/sondresjolyst/garge-api/issues/629)) ([1dbd18a](https://github.com/sondresjolyst/garge-api/commit/1dbd18a3ac5bd9cfbe31a60c4bdeccdb25b12666)), closes [#627](https://github.com/sondresjolyst/garge-api/issues/627)
* **migrations:** fill RestingAtTime nulls without a column default on revert ([#630](https://github.com/sondresjolyst/garge-api/issues/630)) ([a89bdc2](https://github.com/sondresjolyst/garge-api/commit/a89bdc21cf9c4b9ff8800b58a02f0829bf2ffc64)), closes [#620](https://github.com/sondresjolyst/garge-api/issues/620)

## [2.26.0](https://github.com/sondresjolyst/garge-api/compare/v2.25.1...v2.26.0) (2026-12-23)


### Features

* **admin:** show waiting agreement stops in the subscription list ([#623](https://github.com/sondresjolyst/garge-api/issues/623)) ([b23fdd7](https://github.com/sondresjolyst/garge-api/commit/b23fdd75ffcf59247e8af427c18ec098e69b0697))


### Bug Fixes

* **deps:** update AppKit.Pdf to 2.0.4 ([#626](https://github.com/sondresjolyst/garge-api/issues/626)) ([04cb117](https://github.com/sondresjolyst/garge-api/commit/04cb11791019d4937be4191250e004a6153d7c59)), closes [#535](https://github.com/sondresjolyst/garge-api/issues/535)

## [2.25.1](https://github.com/sondresjolyst/garge-api/compare/v2.25.0...v2.25.1) (2026-12-23)


### Bug Fixes

* **account:** remove a user's groups on deletion ([#614](https://github.com/sondresjolyst/garge-api/issues/614)) ([6891b5a](https://github.com/sondresjolyst/garge-api/commit/6891b5ab3ac548eee5d305e3e1c1b4022fad04af)), closes [#612](https://github.com/sondresjolyst/garge-api/issues/612)
* **groups:** remove a device from the user's groups when they lose it ([#617](https://github.com/sondresjolyst/garge-api/issues/617)) ([99320b7](https://github.com/sondresjolyst/garge-api/commit/99320b7412b9629397e34ab7decf051c5ce4b5bd)), closes [#615](https://github.com/sondresjolyst/garge-api/issues/615)
* **migrations:** run covering index statements as one operation ([#619](https://github.com/sondresjolyst/garge-api/issues/619)) ([5e1d1c0](https://github.com/sondresjolyst/garge-api/commit/5e1d1c0290167cac09db8947e1a9ff825f8d821d)), closes [#536](https://github.com/sondresjolyst/garge-api/issues/536)
* **users:** give admin-created users a profile ([#616](https://github.com/sondresjolyst/garge-api/issues/616)) ([98e7535](https://github.com/sondresjolyst/garge-api/commit/98e753589a18350d8c17ce27014548d65d901c2e)), closes [#611](https://github.com/sondresjolyst/garge-api/issues/611)

## [2.25.0](https://github.com/sondresjolyst/garge-api/compare/v2.24.0...v2.25.0) (2026-12-22)


### Features

* **auth:** switch sign-up to the AppKit.Auth sign-up ([#610](https://github.com/sondresjolyst/garge-api/issues/610)) ([23d99f2](https://github.com/sondresjolyst/garge-api/commit/23d99f2a114b2b497d5ef465a14befd46858c9ae)), closes [#565](https://github.com/sondresjolyst/garge-api/issues/565)

## [2.24.0](https://github.com/sondresjolyst/garge-api/compare/v2.23.3...v2.24.0) (2026-12-21)


### Features

* **automation:** stop rules on suspended sensors ([#600](https://github.com/sondresjolyst/garge-api/issues/600)) ([07c65ca](https://github.com/sondresjolyst/garge-api/commit/07c65ca410392f828c0eccc0ea8a9c6ce89893b4))
* **sensors:** anonymize history six months after a device is removed ([#605](https://github.com/sondresjolyst/garge-api/issues/605)) ([54e16b3](https://github.com/sondresjolyst/garge-api/commit/54e16b3eadce1494b3cf9a2bdc1b913cb39b5e3f))


### Bug Fixes

* **accounts:** remove shares when account deletion removes the last owner ([#608](https://github.com/sondresjolyst/garge-api/issues/608)) ([c483e31](https://github.com/sondresjolyst/garge-api/commit/c483e310915dd9698aa0d985b7c27ddea249a367)), closes [#604](https://github.com/sondresjolyst/garge-api/issues/604)
* **automation:** require edit access to both ends of a rule ([#597](https://github.com/sondresjolyst/garge-api/issues/597)) ([de387df](https://github.com/sondresjolyst/garge-api/commit/de387dfa8a0bcb5f59be22a9e0175cb537ac7e0e)), closes [#562](https://github.com/sondresjolyst/garge-api/issues/562)
* **db:** declare the switches name index in the model ([#607](https://github.com/sondresjolyst/garge-api/issues/607)) ([1c2b2fc](https://github.com/sondresjolyst/garge-api/commit/1c2b2fcba37c0ec25000bf6383a0ce6081720e4d)), closes [#598](https://github.com/sondresjolyst/garge-api/issues/598)
* **sensors:** anonymize shared windows in the retention purge ([#602](https://github.com/sondresjolyst/garge-api/issues/602)) ([340ec13](https://github.com/sondresjolyst/garge-api/commit/340ec13306e034e53385373ace0e989194b3e50b))
* **subscriptions:** stop subscriptions of deleted accounts ([#596](https://github.com/sondresjolyst/garge-api/issues/596)) ([927d49d](https://github.com/sondresjolyst/garge-api/commit/927d49dbd93a6f8e76d73b4d69ade348a56ed2b3)), closes [#539](https://github.com/sondresjolyst/garge-api/issues/539)


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet from ec42ae2 to 5cc5fe8 ([bf255da](https://github.com/sondresjolyst/garge-api/commit/bf255dab980efd9831709892c38d8ed4ea17b2cb))
* **docker:** update mcr.microsoft.com/dotnet/sdk from 6a14ece to 2a66030 ([bf255da](https://github.com/sondresjolyst/garge-api/commit/bf255dab980efd9831709892c38d8ed4ea17b2cb))
* **nuget:** update Microsoft.NET.Test.Sdk from 18.12.0 to 18.13.0 ([78afe6e](https://github.com/sondresjolyst/garge-api/commit/78afe6e94eb481e5b776bed83c8ea7609706053b))

## [2.23.3](https://github.com/sondresjolyst/garge-api/compare/v2.23.2...v2.23.3) (2026-12-13)


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet from 529e320 to ec42ae2 ([e89c142](https://github.com/sondresjolyst/garge-api/commit/e89c1423e6f9df9ab89ca4e59e5fa9b22610785b))
* **docker:** update mcr.microsoft.com/dotnet/sdk from df45bb8 to 6a14ece ([e89c142](https://github.com/sondresjolyst/garge-api/commit/e89c1423e6f9df9ab89ca4e59e5fa9b22610785b))
* **nuget:** update microsoft packages to 11.0.1 ([#591](https://github.com/sondresjolyst/garge-api/issues/591)) ([2f9a074](https://github.com/sondresjolyst/garge-api/commit/2f9a074e3dcee725a4332049a83888ce238b65c6))
* **nuget:** update Serilog.AspNetCore from 11.0.0 to 11.0.1 ([dd7845a](https://github.com/sondresjolyst/garge-api/commit/dd7845a4525c80deb64a8cf3085090568d241870))
* **nuget:** update Serilog.Sinks.Console from 6.1.1 to 6.1.2 ([dd7845a](https://github.com/sondresjolyst/garge-api/commit/dd7845a4525c80deb64a8cf3085090568d241870))
* **nuget:** update System.IdentityModel.Tokens.Jwt from 8.23.0 to 8.25.0 ([dd7845a](https://github.com/sondresjolyst/garge-api/commit/dd7845a4525c80deb64a8cf3085090568d241870))
* **nuget:** update xunit.v3 from 4.0.3 to 4.0.4 ([dd7845a](https://github.com/sondresjolyst/garge-api/commit/dd7845a4525c80deb64a8cf3085090568d241870))

## [2.23.2](https://github.com/sondresjolyst/garge-api/compare/v2.23.1...v2.23.2) (2026-12-06)


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet from bc0d665 to ca396ec ([9a5772c](https://github.com/sondresjolyst/garge-api/commit/9a5772cb4dc871281b4376eed0fae80fe26469ae))
* **docker:** update mcr.microsoft.com/dotnet/aspnet from ca396ec to 529e320 ([b217ace](https://github.com/sondresjolyst/garge-api/commit/b217ace25a1c347ec7c70ced2d9346ba8c7a2b58))
* **docker:** update mcr.microsoft.com/dotnet/sdk from 2794448 to df45bb8 ([b217ace](https://github.com/sondresjolyst/garge-api/commit/b217ace25a1c347ec7c70ced2d9346ba8c7a2b58))
* **docker:** update mcr.microsoft.com/dotnet/sdk from 65f3c7c to 2794448 ([9a5772c](https://github.com/sondresjolyst/garge-api/commit/9a5772cb4dc871281b4376eed0fae80fe26469ae))
* **nuget:** update SjolystInnovation.AppKit.Auth from 2.0.0 to 2.1.0 ([b437df2](https://github.com/sondresjolyst/garge-api/commit/b437df2de50d45855c90d89eae981ef373268cf1))
* **nuget:** update SjolystInnovation.AppKit.Vipps from 2.0.0 to 2.1.0 ([b437df2](https://github.com/sondresjolyst/garge-api/commit/b437df2de50d45855c90d89eae981ef373268cf1))

## [2.23.1](https://github.com/sondresjolyst/garge-api/compare/v2.23.0...v2.23.1) (2026-11-22)


### Bug Fixes

* **docker:** ignore bin, obj and the test project at any depth in the build context ([#579](https://github.com/sondresjolyst/garge-api/issues/579)) ([c82f057](https://github.com/sondresjolyst/garge-api/commit/c82f05746fb136ed7d7e0a0dabfb631775ce2d3c))


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet from bfd912c to 12b1135 ([c75602d](https://github.com/sondresjolyst/garge-api/commit/c75602db26202bc371f0fd76d54d1938e88f3cf3))
* **docker:** update mcr.microsoft.com/dotnet/sdk from fe0fd4e to bef136a ([c75602d](https://github.com/sondresjolyst/garge-api/commit/c75602db26202bc371f0fd76d54d1938e88f3cf3))
* **dotnet:** upgrade to .net 11 ([#576](https://github.com/sondresjolyst/garge-api/issues/576)) ([ee2f75e](https://github.com/sondresjolyst/garge-api/commit/ee2f75e93ce97bc19a2deab3d1856c8bb8df36ed))
* **nuget:** update Microsoft.AspNetCore.DataProtection.EntityFrameworkCore from 10.0.14 to 10.0.15 ([0c39252](https://github.com/sondresjolyst/garge-api/commit/0c392526ea8fd5c4a7e7f38662e0a89b6dd8af37))
* **nuget:** update Microsoft.AspNetCore.Identity.EntityFrameworkCore from 10.0.14 to 10.0.15 ([0c39252](https://github.com/sondresjolyst/garge-api/commit/0c392526ea8fd5c4a7e7f38662e0a89b6dd8af37))
* **nuget:** update Microsoft.AspNetCore.OpenApi from 10.0.14 to 10.0.15 ([0c39252](https://github.com/sondresjolyst/garge-api/commit/0c392526ea8fd5c4a7e7f38662e0a89b6dd8af37))
* **nuget:** update Microsoft.AspNetCore.SignalR.Client from 10.0.14 to 10.0.15 ([0c39252](https://github.com/sondresjolyst/garge-api/commit/0c392526ea8fd5c4a7e7f38662e0a89b6dd8af37))
* **nuget:** update Microsoft.AspNetCore.TestHost from 10.0.14 to 10.0.15 ([0c39252](https://github.com/sondresjolyst/garge-api/commit/0c392526ea8fd5c4a7e7f38662e0a89b6dd8af37))
* **nuget:** update Microsoft.EntityFrameworkCore from 10.0.14 to 10.0.15 ([0c39252](https://github.com/sondresjolyst/garge-api/commit/0c392526ea8fd5c4a7e7f38662e0a89b6dd8af37))
* **nuget:** update Microsoft.EntityFrameworkCore.Design from 10.0.14 to 10.0.15 ([0c39252](https://github.com/sondresjolyst/garge-api/commit/0c392526ea8fd5c4a7e7f38662e0a89b6dd8af37))
* **nuget:** update Microsoft.EntityFrameworkCore.InMemory from 10.0.14 to 10.0.15 ([0c39252](https://github.com/sondresjolyst/garge-api/commit/0c392526ea8fd5c4a7e7f38662e0a89b6dd8af37))
* **nuget:** update Microsoft.EntityFrameworkCore.Tools from 10.0.14 to 10.0.15 ([0c39252](https://github.com/sondresjolyst/garge-api/commit/0c392526ea8fd5c4a7e7f38662e0a89b6dd8af37))
* **nuget:** update Microsoft.NET.Test.Sdk from 18.11.0 to 18.12.0 ([0c39252](https://github.com/sondresjolyst/garge-api/commit/0c392526ea8fd5c4a7e7f38662e0a89b6dd8af37))
* **nuget:** update SjolystInnovation.AppKit.AdminStats from 1.0.1 to 1.0.2 ([e1e69ca](https://github.com/sondresjolyst/garge-api/commit/e1e69ca13c5518e49e4ed412f57719cf17e0ce23))
* **nuget:** update SjolystInnovation.AppKit.Auth from 1.1.1 to 1.1.2 ([e1e69ca](https://github.com/sondresjolyst/garge-api/commit/e1e69ca13c5518e49e4ed412f57719cf17e0ce23))
* **nuget:** update SjolystInnovation.AppKit.Hosting from 1.1.1 to 1.1.2 ([e1e69ca](https://github.com/sondresjolyst/garge-api/commit/e1e69ca13c5518e49e4ed412f57719cf17e0ce23))
* **nuget:** update SjolystInnovation.AppKit.Pdf from 1.1.1 to 1.1.2 ([e1e69ca](https://github.com/sondresjolyst/garge-api/commit/e1e69ca13c5518e49e4ed412f57719cf17e0ce23))
* **nuget:** update SjolystInnovation.AppKit.SiteSettings from 1.2.0 to 1.2.1 ([e1e69ca](https://github.com/sondresjolyst/garge-api/commit/e1e69ca13c5518e49e4ed412f57719cf17e0ce23))
* **nuget:** update SjolystInnovation.AppKit.Vipps from 1.4.0 to 1.4.1 ([e1e69ca](https://github.com/sondresjolyst/garge-api/commit/e1e69ca13c5518e49e4ed412f57719cf17e0ce23))
* **nuget:** update xunit.v3 from 4.0.2 to 4.0.3 ([0c39252](https://github.com/sondresjolyst/garge-api/commit/0c392526ea8fd5c4a7e7f38662e0a89b6dd8af37))

## [2.23.0](https://github.com/sondresjolyst/garge-api/compare/v2.22.2...v2.23.0) (2026-11-15)


### Features

* **pairing:** add a pairing token status endpoint ([#563](https://github.com/sondresjolyst/garge-api/issues/563)) ([685b670](https://github.com/sondresjolyst/garge-api/commit/685b670e2e8a666979f2d33a73704b6572d84fcd))


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet from 1a48394 to bfd912c ([bd8e42e](https://github.com/sondresjolyst/garge-api/commit/bd8e42ead22baac26647b73d82e4568a9c5d2e38))
* **docker:** update mcr.microsoft.com/dotnet/sdk from 212fe4c to fe0fd4e ([bd8e42e](https://github.com/sondresjolyst/garge-api/commit/bd8e42ead22baac26647b73d82e4568a9c5d2e38))
* **nuget:** bump the nuget group with 1 update ([#557](https://github.com/sondresjolyst/garge-api/issues/557)) ([41a1211](https://github.com/sondresjolyst/garge-api/commit/41a1211c94edb9b814a3a34891ca7739336ac96c))
* **nuget:** update Mapster from 10.0.13 to 10.0.14 ([77c02dc](https://github.com/sondresjolyst/garge-api/commit/77c02dc15d0447b3fd2442f218df16cc86a5f142))
* **nuget:** update Mapster.DependencyInjection from 10.0.13 to 10.0.14 ([77c02dc](https://github.com/sondresjolyst/garge-api/commit/77c02dc15d0447b3fd2442f218df16cc86a5f142))

## [2.22.2](https://github.com/sondresjolyst/garge-api/compare/v2.22.1...v2.22.2) (2026-11-08)


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet to 1a48394 ([dfa9dfb](https://github.com/sondresjolyst/garge-api/commit/dfa9dfb53bc59657ffec8cc5eace5f47ede7e543))
* **docker:** update mcr.microsoft.com/dotnet/sdk to 212fe4c ([dfa9dfb](https://github.com/sondresjolyst/garge-api/commit/dfa9dfb53bc59657ffec8cc5eace5f47ede7e543))
* **nuget:** update Microsoft.AspNetCore.DataProtection.EntityFrameworkCore from 10.0.13 to 10.0.14 ([210a8bc](https://github.com/sondresjolyst/garge-api/commit/210a8bc1b426ede5dfbb030ed027767ced662c0f))
* **nuget:** update Microsoft.AspNetCore.Identity.EntityFrameworkCore from 10.0.13 to 10.0.14 ([210a8bc](https://github.com/sondresjolyst/garge-api/commit/210a8bc1b426ede5dfbb030ed027767ced662c0f))
* **nuget:** update Microsoft.AspNetCore.OpenApi from 10.0.13 to 10.0.14 ([210a8bc](https://github.com/sondresjolyst/garge-api/commit/210a8bc1b426ede5dfbb030ed027767ced662c0f))
* **nuget:** update Microsoft.AspNetCore.SignalR.Client from 10.0.13 to 10.0.14 ([210a8bc](https://github.com/sondresjolyst/garge-api/commit/210a8bc1b426ede5dfbb030ed027767ced662c0f))
* **nuget:** update Microsoft.AspNetCore.TestHost from 10.0.13 to 10.0.14 ([210a8bc](https://github.com/sondresjolyst/garge-api/commit/210a8bc1b426ede5dfbb030ed027767ced662c0f))
* **nuget:** update Microsoft.EntityFrameworkCore from 10.0.13 to 10.0.14 ([210a8bc](https://github.com/sondresjolyst/garge-api/commit/210a8bc1b426ede5dfbb030ed027767ced662c0f))
* **nuget:** update Microsoft.EntityFrameworkCore.Design from 10.0.13 to 10.0.14 ([210a8bc](https://github.com/sondresjolyst/garge-api/commit/210a8bc1b426ede5dfbb030ed027767ced662c0f))
* **nuget:** update Microsoft.EntityFrameworkCore.InMemory from 10.0.13 to 10.0.14 ([210a8bc](https://github.com/sondresjolyst/garge-api/commit/210a8bc1b426ede5dfbb030ed027767ced662c0f))
* **nuget:** update Microsoft.EntityFrameworkCore.Tools from 10.0.13 to 10.0.14 ([210a8bc](https://github.com/sondresjolyst/garge-api/commit/210a8bc1b426ede5dfbb030ed027767ced662c0f))
* **nuget:** update Swashbuckle.AspNetCore from 10.3.0 to 10.3.1 ([210a8bc](https://github.com/sondresjolyst/garge-api/commit/210a8bc1b426ede5dfbb030ed027767ced662c0f))
* **nuget:** update Swashbuckle.AspNetCore.Annotations from 10.3.0 to 10.3.1 ([210a8bc](https://github.com/sondresjolyst/garge-api/commit/210a8bc1b426ede5dfbb030ed027767ced662c0f))

## [2.22.1](https://github.com/sondresjolyst/garge-api/compare/v2.22.0...v2.22.1) (2026-11-04)


### Bug Fixes

* **battery:** clear values measured from erased readings and generate test fixtures from invented schedules ([#550](https://github.com/sondresjolyst/garge-api/issues/550)) ([8032d83](https://github.com/sondresjolyst/garge-api/commit/8032d8326a1c4e2b1f841e9b12425cc193bdff21))
* **battery:** update erasure, migrated rows and baseline access ([#548](https://github.com/sondresjolyst/garge-api/issues/548)) ([6f284f6](https://github.com/sondresjolyst/garge-api/commit/6f284f61c4d6acc22ca4fc4dde5395c79df7c965))

## [2.22.0](https://github.com/sondresjolyst/garge-api/compare/v2.21.1...v2.22.0) (2026-11-04)


### Features

* **battery:** ratio-based charge detection and settled voltage status ([#545](https://github.com/sondresjolyst/garge-api/issues/545)) ([78ebe02](https://github.com/sondresjolyst/garge-api/commit/78ebe02389effbf89082d2ee4ad92d609edbd424))
* **battery:** work out battery health for each viewer from their own ownership periods ([#547](https://github.com/sondresjolyst/garge-api/issues/547)) ([82f893a](https://github.com/sondresjolyst/garge-api/commit/82f893aba20b0728b550c2f30098ff8dab383a37))

## [2.21.1](https://github.com/sondresjolyst/garge-api/compare/v2.21.0...v2.21.1) (2026-10-25)


### Bug Fixes

* **subscriptions:** end subscriptions on account deletion and stop charges on ended agreements ([#533](https://github.com/sondresjolyst/garge-api/issues/533)) ([dce7a3a](https://github.com/sondresjolyst/garge-api/commit/dce7a3a8e8a501a28573b0619b62cf4a3e48ada2))

## [2.21.0](https://github.com/sondresjolyst/garge-api/compare/v2.20.1...v2.21.0) (2026-10-25)


### Features

* move the VAT threshold and the registration terms check to AppKit ([#531](https://github.com/sondresjolyst/garge-api/issues/531)) ([e58c922](https://github.com/sondresjolyst/garge-api/commit/e58c9225b53f52bba191052f01fc32e9fe80bc21))

## [2.20.1](https://github.com/sondresjolyst/garge-api/compare/v2.20.0...v2.20.1) (2026-10-25)


### Dependencies

* **nuget:** Bump the aspnetcore group with 10 updates ([#528](https://github.com/sondresjolyst/garge-api/issues/528)) ([995ac24](https://github.com/sondresjolyst/garge-api/commit/995ac2420f35a8686551c63cecf6605bf7387f08))

## [2.20.0](https://github.com/sondresjolyst/garge-api/compare/v2.19.1...v2.20.0) (2026-10-23)


### Features

* attach the withdrawal form to the order confirmation email ([#523](https://github.com/sondresjolyst/garge-api/issues/523)) ([14de011](https://github.com/sondresjolyst/garge-api/commit/14de0118b71ffca6aca8b6e81867c117cee8e002))


### Bug Fixes

* cancel the withdrawal form render and name deleted items on the order confirmation ([#526](https://github.com/sondresjolyst/garge-api/issues/526)) ([fb7f748](https://github.com/sondresjolyst/garge-api/commit/fb7f748acea98d204b357b7d37087488a52b1f84))

## [2.19.1](https://github.com/sondresjolyst/garge-api/compare/v2.19.0...v2.19.1) (2026-10-23)


### Miscellaneous Chores

* release 2.19.1 ([#520](https://github.com/sondresjolyst/garge-api/issues/520)) ([fd4d78e](https://github.com/sondresjolyst/garge-api/commit/fd4d78e5708a083b7de00dfc9740e3f7b6e6ceec))

## [2.19.0](https://github.com/sondresjolyst/garge-api/compare/v2.18.1...v2.19.0) (2026-10-22)


### Features

* **security:** encrypt the Data Protection keys with a certificate ([#514](https://github.com/sondresjolyst/garge-api/issues/514)) ([fa11e5c](https://github.com/sondresjolyst/garge-api/commit/fa11e5cedb5751a9dfbe8c5aafcfd18645295238))

## [2.18.1](https://github.com/sondresjolyst/garge-api/compare/v2.18.0...v2.18.1) (2026-10-20)


### Dependencies

* **nuget:** bump `SjolystInnovation.AppKit.Hosting` from 1.0.1 to 1.0.3 ([#505](https://github.com/sondresjolyst/garge-api/issues/505)) ([5996955](https://github.com/sondresjolyst/garge-api/commit/599695563def2ab16538e36e7f2c58363dbfe4da))

## [2.18.0](https://github.com/sondresjolyst/garge-api/compare/v2.17.0...v2.18.0) (2026-10-18)


### Features

* **email:** tag Brevo emails with the app name ([#508](https://github.com/sondresjolyst/garge-api/issues/508)) ([db69716](https://github.com/sondresjolyst/garge-api/commit/db69716671d0dfc6986325eda8f24cf32d8f7f3b))
* **hubs:** authenticate the device hub with a short-lived ticket ([#507](https://github.com/sondresjolyst/garge-api/issues/507)) ([43d5f87](https://github.com/sondresjolyst/garge-api/commit/43d5f872cdf34a4ca299111ba688dada34104ff9))

## [2.17.0](https://github.com/sondresjolyst/garge-api/compare/v2.16.1...v2.17.0) (2026-10-18)


### Features

* **admin:** move user administration onto SjolystInnovation.AppKit.Auth ([#483](https://github.com/sondresjolyst/garge-api/issues/483)) ([ecdf082](https://github.com/sondresjolyst/garge-api/commit/ecdf0827e3fd220b40db60ba34e466f3613991fb)), closes [#478](https://github.com/sondresjolyst/garge-api/issues/478)
* **api:** answer unreadable JSON bodies with 400 through AppKit.Hosting 1.0.1 ([#502](https://github.com/sondresjolyst/garge-api/issues/502)) ([66bef04](https://github.com/sondresjolyst/garge-api/commit/66bef041cf6069bf7475803aa340cd4f069431a1))
* **api:** move company settings and branding onto AppKit.SiteSettings ([#488](https://github.com/sondresjolyst/garge-api/issues/488)) ([c69ee16](https://github.com/sondresjolyst/garge-api/commit/c69ee16eab5def3df082f762f048810b64108860)), closes [#484](https://github.com/sondresjolyst/garge-api/issues/484)
* **api:** serve editable legal pages through AppKit.SiteSettings ([#490](https://github.com/sondresjolyst/garge-api/issues/490)) ([bb5d229](https://github.com/sondresjolyst/garge-api/commit/bb5d2293e7c14fd21b7a806a28320a7b7a753781)), closes [#485](https://github.com/sondresjolyst/garge-api/issues/485)
* **api:** serve email stats and stats history from the AppKit 1.0.1 packages and code account deletion conflicts ([#499](https://github.com/sondresjolyst/garge-api/issues/499)) ([a80311b](https://github.com/sondresjolyst/garge-api/commit/a80311b368180fc108263fae3924cfe9140026f7))
* **auth:** add a logout endpoint that deletes the refresh token ([c6acc72](https://github.com/sondresjolyst/garge-api/commit/c6acc72de5c99fdce02164334a63ea2875c22ca8))
* **auth:** end every session when the password is reset ([8434d86](https://github.com/sondresjolyst/garge-api/commit/8434d8630b4b1fabf9e9b5dcc06bbe844f6cad0c))
* **auth:** send invite emails and move to SjolystInnovation.AppKit.Auth 0.5.0 ([#479](https://github.com/sondresjolyst/garge-api/issues/479)) ([ec7d6d8](https://github.com/sondresjolyst/garge-api/commit/ec7d6d8a502d3bfbb4f46cc44c84daec9e2270ec))
* **auth:** send reset and verification emails through SjolystInnovation.AppKit.Auth ([#482](https://github.com/sondresjolyst/garge-api/issues/482)) ([8e257f9](https://github.com/sondresjolyst/garge-api/commit/8e257f942e7e658a30b46475a330715060306980))
* **auth:** serve sign-in and password reset from SjolystInnovation.AppKit.Auth ([#477](https://github.com/sondresjolyst/garge-api/issues/477)) ([dc11d9f](https://github.com/sondresjolyst/garge-api/commit/dc11d9f1e7f90def93aace402b8112787de0b330))
* **auth:** use SjolystInnovation.AppKit.Auth for Identity, bearer tokens and token cleanup ([#475](https://github.com/sondresjolyst/garge-api/issues/475)) ([f451471](https://github.com/sondresjolyst/garge-api/commit/f45147131df5679a4c75317457caa3f35743f65a))
* **email:** send through SjolystInnovation.AppKit.Email instead of the Brevo SDK ([#476](https://github.com/sondresjolyst/garge-api/issues/476)) ([dca3aa6](https://github.com/sondresjolyst/garge-api/commit/dca3aa67112b5d912ee822292928a2f08eb80446))
* **invoices:** issue a credit note for every refund and let admins refund subscription charges ([1f49430](https://github.com/sondresjolyst/garge-api/commit/1f494306dcd6b54d4510a9018bf86e4a5f6d554e))
* **invoices:** issue a credit note for every refund and let admins refund subscription charges ([#469](https://github.com/sondresjolyst/garge-api/issues/469)) ([d3d158b](https://github.com/sondresjolyst/garge-api/commit/d3d158b9a6ad4dc93096e0d8fdd775adeec0048e))
* **pricing:** store prices as what the customer pays and take VAT out of them ([#457](https://github.com/sondresjolyst/garge-api/issues/457)) ([9f48b77](https://github.com/sondresjolyst/garge-api/commit/9f48b7741cf07eb178b870d03d0757d784185d8c))
* **shop:** record the captured amount and finish partial captures and refunds ([ee065f8](https://github.com/sondresjolyst/garge-api/commit/ee065f86f83cf5809932123b7c54e6bb59bfb77a))
* **subscriptions:** add price increases with 30 days notice ([f93eaba](https://github.com/sondresjolyst/garge-api/commit/f93eaba69a513aa517d1cf9f7fc5b651266373bc))
* **subscriptions:** tell the admins when Vipps refuses a scheduled charge ([62d94f4](https://github.com/sondresjolyst/garge-api/commit/62d94f4741f7d699c3e13d5d94b1c32231eb2966))
* use SjolystInnovation.AppKit.Hosting for startup and rate limiting ([#474](https://github.com/sondresjolyst/garge-api/issues/474)) ([95aff21](https://github.com/sondresjolyst/garge-api/commit/95aff219cd1d4cd285ff22ef648df1d475572673))
* **users:** delete accounts through SjolystInnovation.AppKit.Auth ([#480](https://github.com/sondresjolyst/garge-api/issues/480)) ([ede77ce](https://github.com/sondresjolyst/garge-api/commit/ede77ceb3a9721926ed59a46fa3d4a489b45b35c)), closes [#471](https://github.com/sondresjolyst/garge-api/issues/471)
* **vat:** decide VAT by the date of the sale against a registration date ([e731b47](https://github.com/sondresjolyst/garge-api/commit/e731b47372fb81b147394cedd7e6668b797a3215))
* **vat:** read a plain registration date as midnight in Norway ([83e0a18](https://github.com/sondresjolyst/garge-api/commit/83e0a18e317e1a78f6621e3ec2b34b8d64d1c97c))
* **vat:** track turnover against the VAT threshold and correct sales made before registration ([#458](https://github.com/sondresjolyst/garge-api/issues/458)) ([67d239c](https://github.com/sondresjolyst/garge-api/commit/67d239c8daea9e23481bac1f07ecd231b9bd22ab))


### Bug Fixes

* **api:** answer unhandled errors with a problem details 500 through AddProblemDetails and UseExceptionHandler ([#504](https://github.com/sondresjolyst/garge-api/issues/504)) ([9af5ff7](https://github.com/sondresjolyst/garge-api/commit/9af5ff7a84f5ebfea20872a6a709334c73d7d807)), closes [#503](https://github.com/sondresjolyst/garge-api/issues/503)
* **auth:** keep revoked refresh tokens until they expire ([#472](https://github.com/sondresjolyst/garge-api/issues/472)) ([0d23f9a](https://github.com/sondresjolyst/garge-api/commit/0d23f9a646f8bd0fa7e98af3eb732c9d318e7a81))
* correct Vipps amounts, tax and webhook handling ([#452](https://github.com/sondresjolyst/garge-api/issues/452)) ([809ee99](https://github.com/sondresjolyst/garge-api/commit/809ee99af50d9102d0e4032477d6fe2540cd7c3f))
* **invoices:** mark only invoices with a PDF as already emailed ([1b478e3](https://github.com/sondresjolyst/garge-api/commit/1b478e34f8979d04347fd6f9e53947ffb61ea888))
* **notifications:** listen again after the database connection is lost ([d90792e](https://github.com/sondresjolyst/garge-api/commit/d90792e306fb0c8e4e958633a08bc51ea3e53ea1))
* trust only configured proxies for X-Forwarded-For ([#473](https://github.com/sondresjolyst/garge-api/issues/473)) ([632673d](https://github.com/sondresjolyst/garge-api/commit/632673d3b4fd8d1978c35c189a2acb8426211fdb))
* **vipps:** retry failed charges with new keys and verify capture and refund totals ([#455](https://github.com/sondresjolyst/garge-api/issues/455)) ([4f22f01](https://github.com/sondresjolyst/garge-api/commit/4f22f01d6e329e2a451a4f9282307a054758c038))
* **vipps:** use each payment's own environment and register webhooks in both ([#454](https://github.com/sondresjolyst/garge-api/issues/454)) ([a6ac62b](https://github.com/sondresjolyst/garge-api/commit/a6ac62b500634969a97bafff11bb7a1598f87899))


### Dependencies

* **nuget:** bump `Swashbuckle.AspNetCore.Annotations` from 10.2.3 to 10.3.0 ([#497](https://github.com/sondresjolyst/garge-api/issues/497)) ([b9edf60](https://github.com/sondresjolyst/garge-api/commit/b9edf60f6f95712aad5dce38a43e09b277c370a5))
* **nuget:** bump `Swashbuckle.AspNetCore` from 10.2.3 to 10.3.0 ([#496](https://github.com/sondresjolyst/garge-api/issues/496)) ([cc6607b](https://github.com/sondresjolyst/garge-api/commit/cc6607b71d41dbc44c20e3541d4d7f00ea3b2cbb))
* **nuget:** bump `xunit.v3` from 4.0.1 to 4.0.2 ([#498](https://github.com/sondresjolyst/garge-api/issues/498)) ([ead90c9](https://github.com/sondresjolyst/garge-api/commit/ead90c9bf1a2af40cac9caaaa9f8e42035a090df))

## [2.16.1](https://github.com/sondresjolyst/garge-api/compare/v2.16.0...v2.16.1) (2026-10-04)


### Dependencies

* **nuget:** bump `Moq` from 4.20.72 to 4.21.0 ([#449](https://github.com/sondresjolyst/garge-api/issues/449)) ([d77e88f](https://github.com/sondresjolyst/garge-api/commit/d77e88f8d5e9015c88543d9472f40d7fa72cff9f))
* **nuget:** bump `PuppeteerSharp` from 25.11.0 to 25.12.0 ([#450](https://github.com/sondresjolyst/garge-api/issues/450)) ([113ae26](https://github.com/sondresjolyst/garge-api/commit/113ae26ec3020829b23e50c8816f74757b000484))
* **nuget:** Bump Mapster and Mapster.DependencyInjection ([#448](https://github.com/sondresjolyst/garge-api/issues/448)) ([d623777](https://github.com/sondresjolyst/garge-api/commit/d62377754ed5ea0f56a07303ff8a15d45c36cdf1))

## [2.16.0](https://github.com/sondresjolyst/garge-api/compare/v2.15.0...v2.16.0) (2026-10-03)


### Features

* lease one gateway per shared device, with per-target broker ACLs ([#444](https://github.com/sondresjolyst/garge-api/issues/444)) ([354b5fe](https://github.com/sondresjolyst/garge-api/commit/354b5fe92425bdd0c3ac9f2fd9e1584935131121))

## [2.15.0](https://github.com/sondresjolyst/garge-api/compare/v2.14.1...v2.15.0) (2026-09-28)


### Features

* record whether a device can take Garge Security settings ([#442](https://github.com/sondresjolyst/garge-api/issues/442)) ([cef8223](https://github.com/sondresjolyst/garge-api/commit/cef82234b0ee375e932f4e49425fdf24b93b1464))

## [2.14.1](https://github.com/sondresjolyst/garge-api/compare/v2.14.0...v2.14.1) (2026-09-28)


### Bug Fixes

* stop excluding Migrations folder from Docker build context ([#440](https://github.com/sondresjolyst/garge-api/issues/440)) ([c6e418a](https://github.com/sondresjolyst/garge-api/commit/c6e418ad567d4e06da57f5fa45c2c2b0ab4ec5dd))

## [2.14.0](https://github.com/sondresjolyst/garge-api/compare/v2.13.1...v2.14.0) (2026-09-27)


### Features

* add garge security mode ([#410](https://github.com/sondresjolyst/garge-api/issues/410)) ([bbb03fd](https://github.com/sondresjolyst/garge-api/commit/bbb03fdcfa5d2aa7b3c8a716a67325310933c96c))
* arm only when the device confirms the floor it was sent ([#439](https://github.com/sondresjolyst/garge-api/issues/439)) ([2b1bfed](https://github.com/sondresjolyst/garge-api/commit/2b1bfed8f3c80b378ad9542d11b34ffca1efed2e))

## [2.13.1](https://github.com/sondresjolyst/garge-api/compare/v2.13.0...v2.13.1) (2026-09-27)


### Bug Fixes

* **pairing:** report devices the user already owns as a successful claim ([#436](https://github.com/sondresjolyst/garge-api/issues/436)) ([57d354a](https://github.com/sondresjolyst/garge-api/commit/57d354a2a90c0d46825e2f99d4905b4b41f1fba4))


### Dependencies

* **nuget:** bump `Microsoft.NET.Test.Sdk` from 18.10.0 to 18.10.1 ([#433](https://github.com/sondresjolyst/garge-api/issues/433)) ([7821e03](https://github.com/sondresjolyst/garge-api/commit/7821e031e859342ce7decf929ce9d0d6417d2366))
* **nuget:** bump `PuppeteerSharp` from 25.10.0 to 25.11.0 ([#434](https://github.com/sondresjolyst/garge-api/issues/434)) ([1eb1949](https://github.com/sondresjolyst/garge-api/commit/1eb19493003ffd69c40c6ef0c86852372166d23d))
* **nuget:** bump `System.IdentityModel.Tokens.Jwt` from 8.22.0 to 8.23.0 ([#435](https://github.com/sondresjolyst/garge-api/issues/435)) ([9d99b9c](https://github.com/sondresjolyst/garge-api/commit/9d99b9c9069f18358a8d2ec5f933d1642c30ba9f))

## [2.13.0](https://github.com/sondresjolyst/garge-api/compare/v2.12.8...v2.13.0) (2026-09-26)


### Features

* apply pending migrations at startup ([#429](https://github.com/sondresjolyst/garge-api/issues/429)) ([a831331](https://github.com/sondresjolyst/garge-api/commit/a8313315a015d77f57a193347875e0fb394ea721))

## [2.12.8](https://github.com/sondresjolyst/garge-api/compare/v2.12.7...v2.12.8) (2026-09-25)


### Bug Fixes

* add an anonymous health endpoint ([#425](https://github.com/sondresjolyst/garge-api/issues/425)) ([045fc83](https://github.com/sondresjolyst/garge-api/commit/045fc837d8a68f12ed98174b1147fbc49a7e1c87))

## [2.12.7](https://github.com/sondresjolyst/garge-api/compare/v2.12.6...v2.12.7) (2026-09-21)


### Dependencies

* **nuget:** bump `Microsoft.NET.Test.Sdk` from 18.9.0 to 18.10.0 ([#422](https://github.com/sondresjolyst/garge-api/issues/422)) ([732859e](https://github.com/sondresjolyst/garge-api/commit/732859e3eb9f063602fa521a4da113ec01aa263f))
* **nuget:** bump `xunit.v3` from 4.0.0 to 4.0.1 ([#423](https://github.com/sondresjolyst/garge-api/issues/423)) ([b7a43c8](https://github.com/sondresjolyst/garge-api/commit/b7a43c8531185dd415f4e040971b2c95bb65de27))
* **nuget:** Bump the aspnetcore group with 8 updates ([#421](https://github.com/sondresjolyst/garge-api/issues/421)) ([d2deaad](https://github.com/sondresjolyst/garge-api/commit/d2deaad3c8b5e11a88b46bad4faa0302e3d13a1c))

## [2.12.6](https://github.com/sondresjolyst/garge-api/compare/v2.12.5...v2.12.6) (2026-09-13)


### Dependencies

* **nuget:** bump `PuppeteerSharp` from 25.8.0 to 25.10.0 ([#412](https://github.com/sondresjolyst/garge-api/issues/412)) ([b2c1c66](https://github.com/sondresjolyst/garge-api/commit/b2c1c66dcf276c9884f10b08c3e00f21e9776865))

## [2.12.5](https://github.com/sondresjolyst/garge-api/compare/v2.12.4...v2.12.5) (2026-09-06)


### Dependencies

* **nuget:** bump `brevo_csharp` from 1.1.2 to 1.1.3 ([#408](https://github.com/sondresjolyst/garge-api/issues/408)) ([18cec0a](https://github.com/sondresjolyst/garge-api/commit/18cec0a46ac9ef3131e793a0d181f721842e1995))

## [2.12.4](https://github.com/sondresjolyst/garge-api/compare/v2.12.3...v2.12.4) (2026-08-31)


### Dependencies

* **nuget:** bump `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` from 10.0.10 to 10.0.11 ([#393](https://github.com/sondresjolyst/garge-api/issues/393)) ([47eb5af](https://github.com/sondresjolyst/garge-api/commit/47eb5afe792f990107fd928b35d5d6741009d5bc))
* **nuget:** bump `Microsoft.EntityFrameworkCore.InMemory` from 10.0.10 to 10.0.11 ([#395](https://github.com/sondresjolyst/garge-api/issues/395)) ([9a22d7e](https://github.com/sondresjolyst/garge-api/commit/9a22d7ee4b5152b7a6cff20a8204c10bfc8284f4))
* **nuget:** bump `Microsoft.NET.Test.Sdk` from 18.8.1 to 18.9.0 ([#397](https://github.com/sondresjolyst/garge-api/issues/397)) ([45dee5a](https://github.com/sondresjolyst/garge-api/commit/45dee5a6fd43d9fe6f68db04c087d3fe6f704890))
* **nuget:** bump `PuppeteerSharp` from 25.5.0 to 25.7.0 ([#398](https://github.com/sondresjolyst/garge-api/issues/398)) ([a11f7b4](https://github.com/sondresjolyst/garge-api/commit/a11f7b479ef24fea7c2c949180ac4a52ed196f2e))
* **nuget:** bump `PuppeteerSharp` from 25.7.0 to 25.8.0 ([#403](https://github.com/sondresjolyst/garge-api/issues/403)) ([e7685f2](https://github.com/sondresjolyst/garge-api/commit/e7685f2d4faf476bbca50ca15e54c9c53a3d8e5f))
* **nuget:** Bump Mapster and Mapster.DependencyInjection ([#402](https://github.com/sondresjolyst/garge-api/issues/402)) ([a43cb8a](https://github.com/sondresjolyst/garge-api/commit/a43cb8a3354c0d0b55b9238f043dccc331a11c65))
* **nuget:** Bump Microsoft.EntityFrameworkCore.Design and Microsoft.EntityFrameworkCore.Tools ([#396](https://github.com/sondresjolyst/garge-api/issues/396)) ([377ed25](https://github.com/sondresjolyst/garge-api/commit/377ed25cd2e86b39dd3fda4c4478892ecd4b18db))
* **nuget:** migrate to xunit.v3 4.0.0 ([#406](https://github.com/sondresjolyst/garge-api/issues/406)) ([700e234](https://github.com/sondresjolyst/garge-api/commit/700e234e0f2f12497b05fddef181fb8124c7f958))

## [2.12.3](https://github.com/sondresjolyst/garge-api/compare/v2.12.2...v2.12.3) (2026-08-24)


### Dependencies

* **github-actions:** bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.39.6 to 9.40.0 ([#384](https://github.com/sondresjolyst/garge-api/issues/384)) ([880e4fb](https://github.com/sondresjolyst/garge-api/commit/880e4fb16685d574408cca15f421b32663e66e1f))
* **github-actions:** bump `equinor/ops-actions/.github/workflows/release-please-manifest.yml` from 9.39.6 to 9.40.0 ([#383](https://github.com/sondresjolyst/garge-api/issues/383)) ([994c2c6](https://github.com/sondresjolyst/garge-api/commit/994c2c61e284dfc16b3b78c31c98b4e8e5f6ef3c))
* **nuget:** bump `Microsoft.AspNetCore.Authentication.JwtBearer` from 10.0.10 to 10.0.11 ([#385](https://github.com/sondresjolyst/garge-api/issues/385)) ([9137413](https://github.com/sondresjolyst/garge-api/commit/913741347028b5425278b7466b4f58cb3bfa4673))
* **nuget:** bump `Microsoft.AspNetCore.Identity.EntityFrameworkCore` from 10.0.10 to 10.0.11 ([#387](https://github.com/sondresjolyst/garge-api/issues/387)) ([b13c1cf](https://github.com/sondresjolyst/garge-api/commit/b13c1cf2702d379cc4d800a885d3bb04931e5c8f))
* **nuget:** bump `Microsoft.AspNetCore.OpenApi` from 10.0.10 to 10.0.11 ([#388](https://github.com/sondresjolyst/garge-api/issues/388)) ([cca3e7c](https://github.com/sondresjolyst/garge-api/commit/cca3e7c45b1f3a1f54bda63663c0029cfcc520e9))
* **nuget:** bump `Microsoft.EntityFrameworkCore` from 10.0.10 to 10.0.11 ([#389](https://github.com/sondresjolyst/garge-api/issues/389)) ([5ecbe9c](https://github.com/sondresjolyst/garge-api/commit/5ecbe9ca6a3d74441dddc98ef22ea2c0da91a15f))

## [2.12.2](https://github.com/sondresjolyst/garge-api/compare/v2.12.1...v2.12.2) (2026-08-17)


### Dependencies

* **github-actions:** bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.39.4 to 9.39.6 ([#380](https://github.com/sondresjolyst/garge-api/issues/380)) ([24b5895](https://github.com/sondresjolyst/garge-api/commit/24b5895cb7f2868da26c5b48830c89ca37f83bd1))
* **github-actions:** bump `equinor/ops-actions/.github/workflows/release-please-manifest.yml` from 9.39.4 to 9.39.6 ([#379](https://github.com/sondresjolyst/garge-api/issues/379)) ([b44cbf1](https://github.com/sondresjolyst/garge-api/commit/b44cbf174446866e657799f3036294b8340f0fcc))
* **nuget:** bump `PuppeteerSharp` from 25.4.0 to 25.5.0 ([#381](https://github.com/sondresjolyst/garge-api/issues/381)) ([de15964](https://github.com/sondresjolyst/garge-api/commit/de15964cbedd93fb64b5d706ecc8613e3c67a6b4))

## [2.12.1](https://github.com/sondresjolyst/garge-api/compare/v2.12.0...v2.12.1) (2026-08-10)


### Dependencies

* **github-actions:** bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.39.2 to 9.39.3 ([#371](https://github.com/sondresjolyst/garge-api/issues/371)) ([9c9d8cb](https://github.com/sondresjolyst/garge-api/commit/9c9d8cbc6d99996268e7eb587be6933560e61436))
* **github-actions:** bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.39.3 to 9.39.4 ([#375](https://github.com/sondresjolyst/garge-api/issues/375)) ([342ec49](https://github.com/sondresjolyst/garge-api/commit/342ec49f4784b7c0ad2e21f997fbb59bb9398514))
* **github-actions:** bump `equinor/ops-actions/.github/workflows/release-please-manifest.yml` from 9.39.2 to 9.39.3 ([#370](https://github.com/sondresjolyst/garge-api/issues/370)) ([d6df7ba](https://github.com/sondresjolyst/garge-api/commit/d6df7ba3a817fd474f3a4942d2d490c14868d9e9))
* **github-actions:** bump `equinor/ops-actions/.github/workflows/release-please-manifest.yml` from 9.39.3 to 9.39.4 ([#376](https://github.com/sondresjolyst/garge-api/issues/376)) ([412818d](https://github.com/sondresjolyst/garge-api/commit/412818d199c02899595ec25d58742a7efcfb0d79))
* **nuget:** bump `PuppeteerSharp` from 25.3.4 to 25.4.0 ([#377](https://github.com/sondresjolyst/garge-api/issues/377)) ([0efc998](https://github.com/sondresjolyst/garge-api/commit/0efc9980c055d35ae2c703819c2795a65f34d001))
* **nuget:** bump `System.IdentityModel.Tokens.Jwt` from 8.19.2 to 8.21.0 ([#372](https://github.com/sondresjolyst/garge-api/issues/372)) ([b3beb5d](https://github.com/sondresjolyst/garge-api/commit/b3beb5d6e8d02fa33bc62de92eca0a3682c36706))
* **nuget:** bump `System.IdentityModel.Tokens.Jwt` from 8.21.0 to 8.22.0 ([#378](https://github.com/sondresjolyst/garge-api/issues/378)) ([79b8849](https://github.com/sondresjolyst/garge-api/commit/79b8849003e25f8cde9a6931b266808705f08912))

## [2.12.0](https://github.com/sondresjolyst/garge-api/compare/v2.11.0...v2.12.0) (2026-07-27)


### Features

* device credential provisioning endpoint ([#368](https://github.com/sondresjolyst/garge-api/issues/368)) ([ba0eed1](https://github.com/sondresjolyst/garge-api/commit/ba0eed138315243487280ab8f545e6984286af73))

## [2.11.0](https://github.com/sondresjolyst/garge-api/compare/v2.10.3...v2.11.0) (2026-07-27)


### Features

* pairing token mint and claim endpoints ([#366](https://github.com/sondresjolyst/garge-api/issues/366)) ([08fd9b3](https://github.com/sondresjolyst/garge-api/commit/08fd9b3c8c4f8161faeb53c10e16075c4a0f2e1e))

## [2.10.3](https://github.com/sondresjolyst/garge-api/compare/v2.10.2...v2.10.3) (2026-07-27)


### Dependencies

* **github-actions:** bump `actions/checkout` from 7.0.0 to 7.0.1 ([#352](https://github.com/sondresjolyst/garge-api/issues/352)) ([8fbf068](https://github.com/sondresjolyst/garge-api/commit/8fbf0681e2c8269c13457fbbd0c6ab3f9a42a2aa))
* **github-actions:** bump `actions/setup-dotnet` from 5.4.0 to 6.0.0 ([#350](https://github.com/sondresjolyst/garge-api/issues/350)) ([2512e0d](https://github.com/sondresjolyst/garge-api/commit/2512e0d926fc551df723d8841bd4d39650e71d12))
* **github-actions:** bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.39.1 to 9.39.2 ([#349](https://github.com/sondresjolyst/garge-api/issues/349)) ([ab1b657](https://github.com/sondresjolyst/garge-api/commit/ab1b657b765f84bdc91a52db176162d0d2991f48))
* **github-actions:** bump `equinor/ops-actions/.github/workflows/release-please-manifest.yml` from 9.39.1 to 9.39.2 ([#351](https://github.com/sondresjolyst/garge-api/issues/351)) ([ad64fc4](https://github.com/sondresjolyst/garge-api/commit/ad64fc4876a993b4f9348242e81e48042d0490f5))
* **nuget:** Bump `Mapster` and `Mapster.DependencyInjection` from 10.0.10 to 10.0.11 ([#354](https://github.com/sondresjolyst/garge-api/issues/354)) ([6a7a27b](https://github.com/sondresjolyst/garge-api/commit/6a7a27b1a60883146949e8865fbe322c4b7f991a))
* **nuget:** bump `Microsoft.AspNetCore.Authentication.JwtBearer` from 10.0.9 to 10.0.10 ([#355](https://github.com/sondresjolyst/garge-api/issues/355)) ([03fa483](https://github.com/sondresjolyst/garge-api/commit/03fa48307f8265f58a7dcd5b5078f70d77f94a67))
* **nuget:** Bump `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` and `Microsoft.EntityFrameworkCore` from 10.0.9 to 10.0.10 ([#356](https://github.com/sondresjolyst/garge-api/issues/356)) ([e37d66b](https://github.com/sondresjolyst/garge-api/commit/e37d66b544544eccd42a1d807fcbb43322f57817))
* **nuget:** Bump `Microsoft.AspNetCore.Identity.EntityFrameworkCore` from 10.0.9 to 10.0.10 ([#357](https://github.com/sondresjolyst/garge-api/issues/357)) ([4e8ab56](https://github.com/sondresjolyst/garge-api/commit/4e8ab566cae327db7abf883b9080e3b25799d77e))
* **nuget:** Bump `Microsoft.AspNetCore.OpenApi` from 10.0.9 to 10.0.10 ([#358](https://github.com/sondresjolyst/garge-api/issues/358)) ([4e84115](https://github.com/sondresjolyst/garge-api/commit/4e84115c5b6b1e187d5290b33dfc6bc0d321c58f))
* **nuget:** Bump `Microsoft.EntityFrameworkCore.Design` and `Microsoft.EntityFrameworkCore.Tools` from 10.0.9 to 10.0.10 ([#362](https://github.com/sondresjolyst/garge-api/issues/362)) ([81e5abb](https://github.com/sondresjolyst/garge-api/commit/81e5abb96515d2fdd778f9b2f38ec3cd4d2f9f5f))
* **nuget:** bump `Microsoft.EntityFrameworkCore.InMemory` from 10.0.9 to 10.0.10 ([#361](https://github.com/sondresjolyst/garge-api/issues/361)) ([b75a582](https://github.com/sondresjolyst/garge-api/commit/b75a5827d4cdf316a6cb4b68eca7bda7bafe8f90))
* **nuget:** bump `Microsoft.NET.Test.Sdk` from 18.7.0 to 18.8.1 ([#363](https://github.com/sondresjolyst/garge-api/issues/363)) ([6e88878](https://github.com/sondresjolyst/garge-api/commit/6e888786e385047e25eb286c78eedf417aab9916))
* **nuget:** bump `PuppeteerSharp` from 25.3.3 to 25.3.4 ([#364](https://github.com/sondresjolyst/garge-api/issues/364)) ([aa492b0](https://github.com/sondresjolyst/garge-api/commit/aa492b02ddc5a474f3c15b6e82ff63eefc249147))
* **nuget:** bump `System.IdentityModel.Tokens.Jwt` from 8.19.1 to 8.19.2 ([#365](https://github.com/sondresjolyst/garge-api/issues/365)) ([73cb1d7](https://github.com/sondresjolyst/garge-api/commit/73cb1d7ab1a113fb5e586803810b99cb666dbafc))

## [2.10.2](https://github.com/sondresjolyst/garge-api/compare/v2.10.1...v2.10.2) (2026-07-20)


### Dependencies

* bump `actions/setup-dotnet` from 5.3.0 to 5.4.0 ([#332](https://github.com/sondresjolyst/garge-api/issues/332)) ([c87fc8e](https://github.com/sondresjolyst/garge-api/commit/c87fc8e1faaca89dbcb2a9a07ffb2739fc1c3c46))
* bump `AutoMapper` from 16.1.1 to 16.2.0 ([#342](https://github.com/sondresjolyst/garge-api/issues/342)) ([1fa2db8](https://github.com/sondresjolyst/garge-api/commit/1fa2db896a0f21952e0d3c5030203510bfc19ea7))
* bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.38.3 to 9.38.4 ([#330](https://github.com/sondresjolyst/garge-api/issues/330)) ([66dd68d](https://github.com/sondresjolyst/garge-api/commit/66dd68d705853733e39a669fe4fdb89cfe434a34))
* bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.38.4 to 9.39.1 ([#340](https://github.com/sondresjolyst/garge-api/issues/340)) ([7fcda6e](https://github.com/sondresjolyst/garge-api/commit/7fcda6e5c3f04954721d6b12c5249117f7b807ed))
* bump `equinor/ops-actions/.github/workflows/release-please-manifest.yml` from 9.38.3 to 9.38.4 ([#331](https://github.com/sondresjolyst/garge-api/issues/331)) ([ae7614c](https://github.com/sondresjolyst/garge-api/commit/ae7614ce19e744871bd00cc70996f8c48a6685d8))
* bump `equinor/ops-actions/.github/workflows/release-please-manifest.yml` from 9.38.4 to 9.39.1 ([#341](https://github.com/sondresjolyst/garge-api/issues/341)) ([f029401](https://github.com/sondresjolyst/garge-api/commit/f0294014de817047ddfa293556d6e6be29b90a99))
* Bump `Mapster` and `Mapster.DependencyInjection` from 10.0.8 to 10.0.9 ([#334](https://github.com/sondresjolyst/garge-api/issues/334)) ([34923f3](https://github.com/sondresjolyst/garge-api/commit/34923f31dc107a0c353754e49010fdb331ee8a61))
* bump `Microsoft.NET.Test.Sdk` from 18.6.0 to 18.7.0 ([#335](https://github.com/sondresjolyst/garge-api/issues/335)) ([b971aea](https://github.com/sondresjolyst/garge-api/commit/b971aeaf894da71e4c01ea57eca1c8fce15fd78d))
* bump `Npgsql.EntityFrameworkCore.PostgreSQL` from 10.0.2 to 10.0.3 ([#346](https://github.com/sondresjolyst/garge-api/issues/346)) ([2ed6dd5](https://github.com/sondresjolyst/garge-api/commit/2ed6dd5021cf09ff0450ea93c778605891684277))
* bump `PuppeteerSharp` from 25.1.2 to 25.2.1 ([#336](https://github.com/sondresjolyst/garge-api/issues/336)) ([76e8158](https://github.com/sondresjolyst/garge-api/commit/76e8158a64c3e2bdc31697cb607ce651d0063318))
* bump `PuppeteerSharp` from 25.2.1 to 25.3.1 ([#345](https://github.com/sondresjolyst/garge-api/issues/345)) ([ecf8340](https://github.com/sondresjolyst/garge-api/commit/ecf834082b25bb0da23869fe28b294389a9ceb70))
* bump `PuppeteerSharp` from 25.3.1 to 25.3.3 ([#347](https://github.com/sondresjolyst/garge-api/issues/347)) ([19174fd](https://github.com/sondresjolyst/garge-api/commit/19174fd2dd82ca70ae8c14532e95dbde9d5b90b8))
* bump `Swashbuckle.AspNetCore.Annotations` from 10.2.2 to 10.2.3 ([#338](https://github.com/sondresjolyst/garge-api/issues/338)) ([64d7087](https://github.com/sondresjolyst/garge-api/commit/64d70879c2c4743ba156275822d78b7649704810))
* bump `Swashbuckle.AspNetCore` from 10.2.2 to 10.2.3 ([#337](https://github.com/sondresjolyst/garge-api/issues/337)) ([426bd0e](https://github.com/sondresjolyst/garge-api/commit/426bd0ef82ee8e2778bc35327ed61c93a9c5df05))
* Bump Mapster and Mapster.DependencyInjection ([#344](https://github.com/sondresjolyst/garge-api/issues/344)) ([4cdf231](https://github.com/sondresjolyst/garge-api/commit/4cdf231d69df7af30cdae6c9217b01aa204d2fd4))

## [2.10.1](https://github.com/sondresjolyst/garge-api/compare/v2.10.0...v2.10.1) (2026-07-05)


### Bug Fixes

* detect charger disconnect for full-charge events ([#328](https://github.com/sondresjolyst/garge-api/issues/328)) ([ca35459](https://github.com/sondresjolyst/garge-api/commit/ca35459ef3ece8a4ebc22b01c343dd4c7899f2ac))

## [2.10.0](https://github.com/sondresjolyst/garge-api/compare/v2.9.3...v2.10.0) (2026-06-29)


### Features

* per-user voltage color thresholds ([#327](https://github.com/sondresjolyst/garge-api/issues/327)) ([fb0f73e](https://github.com/sondresjolyst/garge-api/commit/fb0f73e88f1acd1bff2bb7d7e7c50c5a8ee3d38a))


### Dependencies

* bump `actions/checkout` from 6.0.3 to 7.0.0 ([#321](https://github.com/sondresjolyst/garge-api/issues/321)) ([8dcdf7f](https://github.com/sondresjolyst/garge-api/commit/8dcdf7f4c4044d91e61c050c0d72249b38ade098))
* bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.38.2 to 9.38.3 ([#322](https://github.com/sondresjolyst/garge-api/issues/322)) ([0841383](https://github.com/sondresjolyst/garge-api/commit/0841383c892b863483adc62887018a5bdc47cef0))
* bump `equinor/ops-actions/.github/workflows/release-please-manifest.yml` from 9.38.2 to 9.38.3 ([#320](https://github.com/sondresjolyst/garge-api/issues/320)) ([30ee43b](https://github.com/sondresjolyst/garge-api/commit/30ee43ba3dcd6041d3d41acefa723386e0d9bb41))
* bump `PuppeteerSharp` from 25.1.0 to 25.1.2 ([#323](https://github.com/sondresjolyst/garge-api/issues/323)) ([1330f89](https://github.com/sondresjolyst/garge-api/commit/1330f89fcb3617dea6b9f0adfc002f0e47ddc948))
* bump `Swashbuckle.AspNetCore.Annotations` from 10.2.1 to 10.2.2 ([#325](https://github.com/sondresjolyst/garge-api/issues/325)) ([317a97a](https://github.com/sondresjolyst/garge-api/commit/317a97abd4974ef7311cbcf314000e3f9b12dbc3))
* bump `Swashbuckle.AspNetCore` from 10.2.1 to 10.2.2 ([#324](https://github.com/sondresjolyst/garge-api/issues/324)) ([594d5dd](https://github.com/sondresjolyst/garge-api/commit/594d5ddf51095397de876f3eb3285857b931960c))

## [2.9.3](https://github.com/sondresjolyst/garge-api/compare/v2.9.2...v2.9.3) (2026-06-22)


### Dependencies

* Bump `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` and `Microsoft.EntityFrameworkCore` from 10.0.8 to 10.0.9 ([#313](https://github.com/sondresjolyst/garge-api/issues/313)) ([816eec4](https://github.com/sondresjolyst/garge-api/commit/816eec4237c3bb8478e10d23ed9266af86b5405a))

## [2.9.2](https://github.com/sondresjolyst/garge-api/compare/v2.9.1...v2.9.2) (2026-06-22)


### Dependencies

* bump `actions/checkout` from 6.0.2 to 6.0.3 ([#300](https://github.com/sondresjolyst/garge-api/issues/300)) ([0c1d533](https://github.com/sondresjolyst/garge-api/commit/0c1d5332b90ab86960b9e923d7642497d130606a))
* bump `actions/setup-dotnet` from 5.2.0 to 5.3.0 ([#293](https://github.com/sondresjolyst/garge-api/issues/293)) ([6613a5b](https://github.com/sondresjolyst/garge-api/commit/6613a5bc889f2914965ede693f5450fc23202dae))
* bump `coverlet.collector` from 10.0.0 to 10.0.1 ([#287](https://github.com/sondresjolyst/garge-api/issues/287)) ([4d62a6c](https://github.com/sondresjolyst/garge-api/commit/4d62a6c287b5d88f76c6d3c7a36b7de9cd99d423))
* bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.38.0 to 9.38.1 ([#294](https://github.com/sondresjolyst/garge-api/issues/294)) ([7be6122](https://github.com/sondresjolyst/garge-api/commit/7be6122b5aebc9d5985aa68bd44c51dca8d5ba5a))
* bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.38.1 to 9.38.2 ([#301](https://github.com/sondresjolyst/garge-api/issues/301)) ([694ca9e](https://github.com/sondresjolyst/garge-api/commit/694ca9e11790dca59000ff21ed1e8f9f822824b0))
* bump `equinor/ops-actions/.github/workflows/release-please.yml` from 9.38.0 to 9.38.1 ([#292](https://github.com/sondresjolyst/garge-api/issues/292)) ([324f488](https://github.com/sondresjolyst/garge-api/commit/324f488ba10f19b20c63db74ba927df02cef732b))
* bump `equinor/ops-actions/.github/workflows/release-please.yml` from 9.38.1 to 9.38.2 ([#302](https://github.com/sondresjolyst/garge-api/issues/302)) ([097a703](https://github.com/sondresjolyst/garge-api/commit/097a703415f06079be7a0380ae4720e9268f0573))
* bump `Mapster` and `Mapster.DependencyInjection` from 10.0.7 to 10.0.8 ([#311](https://github.com/sondresjolyst/garge-api/issues/311)) ([653936e](https://github.com/sondresjolyst/garge-api/commit/653936e7c944b46c64feb677b6c10fa1f57650de))
* bump `Microsoft.AspNetCore.Authentication.JwtBearer` from 10.0.8 to 10.0.9 ([#312](https://github.com/sondresjolyst/garge-api/issues/312)) ([1a07ca7](https://github.com/sondresjolyst/garge-api/commit/1a07ca75d6ae587f79aa359d255f4bc521890110))
* bump `Microsoft.AspNetCore.Identity.EntityFrameworkCore` from 10.0.8 to 10.0.9 ([#314](https://github.com/sondresjolyst/garge-api/issues/314)) ([ca723de](https://github.com/sondresjolyst/garge-api/commit/ca723de5daea3b92e053a725ad50c3cf44d72ad9))
* bump `Microsoft.AspNetCore.OpenApi` from 10.0.8 to 10.0.9 ([#315](https://github.com/sondresjolyst/garge-api/issues/315)) ([165bae4](https://github.com/sondresjolyst/garge-api/commit/165bae453b849dbe2bc505a161effeec91663e20))
* bump `Microsoft.EntityFrameworkCore.Design` from 10.0.7 to 10.0.8 ([#288](https://github.com/sondresjolyst/garge-api/issues/288)) ([4720d35](https://github.com/sondresjolyst/garge-api/commit/4720d351e9ac0eb3ef031e1a55e9b4689dd8bce7))
* bump `Microsoft.EntityFrameworkCore.InMemory` from 10.0.7 to 10.0.8 ([#289](https://github.com/sondresjolyst/garge-api/issues/289)) ([cc68f4f](https://github.com/sondresjolyst/garge-api/commit/cc68f4ff1d90b80cf9bf50d7b4867542e21e9dfd))
* bump `Microsoft.EntityFrameworkCore.Tools` from 10.0.7 to 10.0.8 ([#290](https://github.com/sondresjolyst/garge-api/issues/290)) ([0047f23](https://github.com/sondresjolyst/garge-api/commit/0047f235002ec0de9304b14962ebb25d94e27f5a))
* bump `Microsoft.Extensions.Logging.Abstractions` from 10.0.7 to 10.0.8 ([#291](https://github.com/sondresjolyst/garge-api/issues/291)) ([87c5a5a](https://github.com/sondresjolyst/garge-api/commit/87c5a5afe0d95bd67dde0f14a18330a31e253ba4))
* bump `Microsoft.NET.Test.Sdk` from 18.5.1 to 18.6.0 ([#295](https://github.com/sondresjolyst/garge-api/issues/295)) ([dc965c3](https://github.com/sondresjolyst/garge-api/commit/dc965c3420c23164c315324cbc9c1e74e76f0d9e))
* bump `Npgsql.EntityFrameworkCore.PostgreSQL` from 10.0.1 to 10.0.2 ([#296](https://github.com/sondresjolyst/garge-api/issues/296)) ([fc797b5](https://github.com/sondresjolyst/garge-api/commit/fc797b5827432d112dabd842fcd3d54faa6b7c4b))
* bump `PuppeteerSharp` from 24.42.0 to 25.0.4 ([#297](https://github.com/sondresjolyst/garge-api/issues/297)) ([2f01722](https://github.com/sondresjolyst/garge-api/commit/2f017220013172e7e5c6acb6d53239e4208027b6))
* bump `PuppeteerSharp` from 25.0.4 to 25.1.0 ([#303](https://github.com/sondresjolyst/garge-api/issues/303)) ([1872130](https://github.com/sondresjolyst/garge-api/commit/18721308bf8c169257744275830e1c07f18de2d9))
* bump `Swashbuckle.AspNetCore.Annotations` from 10.1.7 to 10.2.0 ([#299](https://github.com/sondresjolyst/garge-api/issues/299)) ([1e05aa0](https://github.com/sondresjolyst/garge-api/commit/1e05aa0f6e5be00b680a73ceb008f1615f20bda1))
* bump `Swashbuckle.AspNetCore.Annotations` from 10.2.0 to 10.2.1 ([#305](https://github.com/sondresjolyst/garge-api/issues/305)) ([e7687f3](https://github.com/sondresjolyst/garge-api/commit/e7687f39c70be05018487eeeb8619fc441f2f167))
* bump `Swashbuckle.AspNetCore` from 10.1.7 to 10.2.0 ([#298](https://github.com/sondresjolyst/garge-api/issues/298)) ([4a62db4](https://github.com/sondresjolyst/garge-api/commit/4a62db4841438b526e2b287432f2bae4e049a97a))
* bump `Swashbuckle.AspNetCore` from 10.2.0 to 10.2.1 ([#304](https://github.com/sondresjolyst/garge-api/issues/304)) ([979e3f0](https://github.com/sondresjolyst/garge-api/commit/979e3f03f3d2b069bdfe199e9de5a04fc6b3f152))
* bump `System.IdentityModel.Tokens.Jwt` from 8.18.0 to 8.19.1 ([#306](https://github.com/sondresjolyst/garge-api/issues/306)) ([6c20c6b](https://github.com/sondresjolyst/garge-api/commit/6c20c6bba2194d1f34b688544290b9e42e988d05))

## [2.9.1](https://github.com/sondresjolyst/garge-api/compare/v2.9.0...v2.9.1) (2026-06-21)


### Bug Fixes

* **api:** ship sensor-data validation fix and access/sharing refactor ([#285](https://github.com/sondresjolyst/garge-api/issues/285)) ([c94adca](https://github.com/sondresjolyst/garge-api/commit/c94adca172f82768708a65ebc498cb3c2bf055cd))
* clear lockout on reset + show cooldown message on login ([#272](https://github.com/sondresjolyst/garge-api/issues/272)) ([ba1a0d9](https://github.com/sondresjolyst/garge-api/commit/ba1a0d97a9e8c0a3104f5af2819cdf36ccaa6799))


### Dependencies

* bump `actions/checkout` from 6.0.2 to 6.0.3 ([#300](https://github.com/sondresjolyst/garge-api/issues/300)) ([0c1d533](https://github.com/sondresjolyst/garge-api/commit/0c1d5332b90ab86960b9e923d7642497d130606a))
* bump `actions/setup-dotnet` from 5.2.0 to 5.3.0 ([#293](https://github.com/sondresjolyst/garge-api/issues/293)) ([6613a5b](https://github.com/sondresjolyst/garge-api/commit/6613a5bc889f2914965ede693f5450fc23202dae))
* bump `BCrypt.Net-Next` from 4.1.0 to 4.2.0 ([#276](https://github.com/sondresjolyst/garge-api/issues/276)) ([fde079b](https://github.com/sondresjolyst/garge-api/commit/fde079b53203d4ef7efb29791c7e404657574cf1))
* bump `coverlet.collector` from 10.0.0 to 10.0.1 ([#287](https://github.com/sondresjolyst/garge-api/issues/287)) ([4d62a6c](https://github.com/sondresjolyst/garge-api/commit/4d62a6c287b5d88f76c6d3c7a36b7de9cd99d423))
* bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.37.3 to 9.38.0 ([#275](https://github.com/sondresjolyst/garge-api/issues/275)) ([d51e909](https://github.com/sondresjolyst/garge-api/commit/d51e909ae21e13c5754b2e13b42d0ac96b62c49c))
* bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.38.0 to 9.38.1 ([#294](https://github.com/sondresjolyst/garge-api/issues/294)) ([7be6122](https://github.com/sondresjolyst/garge-api/commit/7be6122b5aebc9d5985aa68bd44c51dca8d5ba5a))
* bump `equinor/ops-actions/.github/workflows/docker.yml` from 9.38.1 to 9.38.2 ([#301](https://github.com/sondresjolyst/garge-api/issues/301)) ([694ca9e](https://github.com/sondresjolyst/garge-api/commit/694ca9e11790dca59000ff21ed1e8f9f822824b0))
* bump `equinor/ops-actions/.github/workflows/release-please.yml` from 9.37.3 to 9.38.0 ([#274](https://github.com/sondresjolyst/garge-api/issues/274)) ([13b7c36](https://github.com/sondresjolyst/garge-api/commit/13b7c36202e87a7f2f42c4de86e0679fe86fdd99))
* bump `equinor/ops-actions/.github/workflows/release-please.yml` from 9.38.0 to 9.38.1 ([#292](https://github.com/sondresjolyst/garge-api/issues/292)) ([324f488](https://github.com/sondresjolyst/garge-api/commit/324f488ba10f19b20c63db74ba927df02cef732b))
* bump `equinor/ops-actions/.github/workflows/release-please.yml` from 9.38.1 to 9.38.2 ([#302](https://github.com/sondresjolyst/garge-api/issues/302)) ([097a703](https://github.com/sondresjolyst/garge-api/commit/097a703415f06079be7a0380ae4720e9268f0573))
* bump `Microsoft.AspNetCore.Authentication.JwtBearer` from 10.0.7 to 10.0.8 ([#277](https://github.com/sondresjolyst/garge-api/issues/277)) ([4d34aa4](https://github.com/sondresjolyst/garge-api/commit/4d34aa4d4334d512738b56515dbd42da9127fa00))
* bump `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` and `Microsoft.EntityFrameworkCore` from 10.0.7 to 10.0.8 ([#278](https://github.com/sondresjolyst/garge-api/issues/278)) ([f02df7a](https://github.com/sondresjolyst/garge-api/commit/f02df7a0bb6affb226c76dfb04db5b62e273aa7f))
* bump `Microsoft.AspNetCore.Identity.EntityFrameworkCore` from 10.0.7 to 10.0.8 ([#279](https://github.com/sondresjolyst/garge-api/issues/279)) ([5a1bd14](https://github.com/sondresjolyst/garge-api/commit/5a1bd148438ae40aa654017a26139f5e8b404db9))
* bump `Microsoft.AspNetCore.OpenApi` from 10.0.7 to 10.0.8 ([#280](https://github.com/sondresjolyst/garge-api/issues/280)) ([c6b2ef8](https://github.com/sondresjolyst/garge-api/commit/c6b2ef8cce83840bb377c696e6ba891b1663643a))
* bump `Microsoft.EntityFrameworkCore.Design` from 10.0.7 to 10.0.8 ([#288](https://github.com/sondresjolyst/garge-api/issues/288)) ([4720d35](https://github.com/sondresjolyst/garge-api/commit/4720d351e9ac0eb3ef031e1a55e9b4689dd8bce7))
* bump `Microsoft.EntityFrameworkCore.InMemory` from 10.0.7 to 10.0.8 ([#289](https://github.com/sondresjolyst/garge-api/issues/289)) ([cc68f4f](https://github.com/sondresjolyst/garge-api/commit/cc68f4ff1d90b80cf9bf50d7b4867542e21e9dfd))
* bump `Microsoft.EntityFrameworkCore.Tools` from 10.0.7 to 10.0.8 ([#290](https://github.com/sondresjolyst/garge-api/issues/290)) ([0047f23](https://github.com/sondresjolyst/garge-api/commit/0047f235002ec0de9304b14962ebb25d94e27f5a))
* bump `Microsoft.Extensions.Logging.Abstractions` from 10.0.7 to 10.0.8 ([#291](https://github.com/sondresjolyst/garge-api/issues/291)) ([87c5a5a](https://github.com/sondresjolyst/garge-api/commit/87c5a5afe0d95bd67dde0f14a18330a31e253ba4))
* bump `Microsoft.NET.Test.Sdk` from 18.5.1 to 18.6.0 ([#295](https://github.com/sondresjolyst/garge-api/issues/295)) ([dc965c3](https://github.com/sondresjolyst/garge-api/commit/dc965c3420c23164c315324cbc9c1e74e76f0d9e))
* bump `Npgsql.EntityFrameworkCore.PostgreSQL` from 10.0.1 to 10.0.2 ([#296](https://github.com/sondresjolyst/garge-api/issues/296)) ([fc797b5](https://github.com/sondresjolyst/garge-api/commit/fc797b5827432d112dabd842fcd3d54faa6b7c4b))
* bump `PuppeteerSharp` from 24.42.0 to 25.0.4 ([#297](https://github.com/sondresjolyst/garge-api/issues/297)) ([2f01722](https://github.com/sondresjolyst/garge-api/commit/2f017220013172e7e5c6acb6d53239e4208027b6))
* bump `PuppeteerSharp` from 25.0.4 to 25.1.0 ([#303](https://github.com/sondresjolyst/garge-api/issues/303)) ([1872130](https://github.com/sondresjolyst/garge-api/commit/18721308bf8c169257744275830e1c07f18de2d9))
* bump `Swashbuckle.AspNetCore.Annotations` from 10.1.7 to 10.2.0 ([#299](https://github.com/sondresjolyst/garge-api/issues/299)) ([1e05aa0](https://github.com/sondresjolyst/garge-api/commit/1e05aa0f6e5be00b680a73ceb008f1615f20bda1))
* bump `Swashbuckle.AspNetCore.Annotations` from 10.2.0 to 10.2.1 ([#305](https://github.com/sondresjolyst/garge-api/issues/305)) ([e7687f3](https://github.com/sondresjolyst/garge-api/commit/e7687f39c70be05018487eeeb8619fc441f2f167))
* bump `Swashbuckle.AspNetCore` from 10.1.7 to 10.2.0 ([#298](https://github.com/sondresjolyst/garge-api/issues/298)) ([4a62db4](https://github.com/sondresjolyst/garge-api/commit/4a62db4841438b526e2b287432f2bae4e049a97a))
* bump `Swashbuckle.AspNetCore` from 10.2.0 to 10.2.1 ([#304](https://github.com/sondresjolyst/garge-api/issues/304)) ([979e3f0](https://github.com/sondresjolyst/garge-api/commit/979e3f03f3d2b069bdfe199e9de5a04fc6b3f152))
* bump `System.IdentityModel.Tokens.Jwt` from 8.18.0 to 8.19.1 ([#306](https://github.com/sondresjolyst/garge-api/issues/306)) ([6c20c6b](https://github.com/sondresjolyst/garge-api/commit/6c20c6bba2194d1f34b688544290b9e42e988d05))

## [2.9.1](https://github.com/sondresjolyst/garge-api/compare/v2.9.0...v2.9.1) (2026-05-25)


### Bug Fixes

* **api:** ship sensor-data validation fix and access/sharing refactor ([#285](https://github.com/sondresjolyst/garge-api/issues/285)) ([c94adca](https://github.com/sondresjolyst/garge-api/commit/c94adca172f82768708a65ebc498cb3c2bf055cd))
* clear lockout on reset + show cooldown message on login ([#272](https://github.com/sondresjolyst/garge-api/issues/272)) ([ba1a0d9](https://github.com/sondresjolyst/garge-api/commit/ba1a0d97a9e8c0a3104f5af2819cdf36ccaa6799))

## [2.9.0](https://github.com/sondresjolyst/garge-api/compare/v2.8.1...v2.9.0) (2026-05-23)


### Features

* anonymize telemetry on account deletion + fix orphan bug ([#252](https://github.com/sondresjolyst/garge-api/issues/252)) ([9c413ca](https://github.com/sondresjolyst/garge-api/commit/9c413ca55ace1a3ad05de634c66450764a74a565))
* anonymized telemetry store + anonymization routine ([#251](https://github.com/sondresjolyst/garge-api/issues/251)) ([4cc85a2](https://github.com/sondresjolyst/garge-api/commit/4cc85a2902b9e6e09bc3a08264d93ea3f832675a))
* brand the auth code emails (verification + password reset) ([#261](https://github.com/sondresjolyst/garge-api/issues/261)) ([268a295](https://github.com/sondresjolyst/garge-api/commit/268a29542e856577785a5d599ff0a2fa7ae7d5e7))
* daily quota reconciliation job ([#255](https://github.com/sondresjolyst/garge-api/issues/255)) ([c009e90](https://github.com/sondresjolyst/garge-api/commit/c009e90ee21f8c85adc7e642948465f36e39ab74))
* data-retention opt-out + suspension cap purge ([#256](https://github.com/sondresjolyst/garge-api/issues/256)) ([a3cd775](https://github.com/sondresjolyst/garge-api/commit/a3cd775fee40a8850a33e11871776362d2a865b7))
* device sharing (sensors + switches, Read/Edit) + docs ([#267](https://github.com/sondresjolyst/garge-api/issues/267)) ([6ff3747](https://github.com/sondresjolyst/garge-api/commit/6ff37476ff0cd579c98906fec3db91ed2b329dcf))
* enforce sensor suspension - read-gating + toggle ([#254](https://github.com/sondresjolyst/garge-api/issues/254)) ([093e4dd](https://github.com/sondresjolyst/garge-api/commit/093e4dd0c310e2c6a14769508ed04574a683f5a9))
* reflect user churn in admin stats + deleted-user toggle ([#265](https://github.com/sondresjolyst/garge-api/issues/265)) ([eec30d6](https://github.com/sondresjolyst/garge-api/commit/eec30d607127a337a8a45349afa8f83df83dcee8))
* stat snapshots, deletion PII scrub, and 5y deleted-user purge ([#266](https://github.com/sondresjolyst/garge-api/issues/266)) ([2c6e19b](https://github.com/sondresjolyst/garge-api/commit/2c6e19b3df56771e2c487bc30bfa1bf936036876))
* suspension state + paid-period grace in capacity ([#253](https://github.com/sondresjolyst/garge-api/issues/253)) ([75d1ce1](https://github.com/sondresjolyst/garge-api/commit/75d1ce1f6deff35db3d0fd1e2f0ca0cae429649b))


### Bug Fixes

* clear build warnings; professionalize endpoint docs and comments ([#268](https://github.com/sondresjolyst/garge-api/issues/268)) ([6a0760a](https://github.com/sondresjolyst/garge-api/commit/6a0760a2fa40f7463c789b216778dafbd08f885d))
* exempt subscription-bypass roles from auto-suspend and ML purge ([#263](https://github.com/sondresjolyst/garge-api/issues/263)) ([f2e2ff1](https://github.com/sondresjolyst/garge-api/commit/f2e2ff176f1e8ade304e3b36435b857afb31b251))
* make account erasure succeed and run atomically ([#260](https://github.com/sondresjolyst/garge-api/issues/260)) ([6ac6909](https://github.com/sondresjolyst/garge-api/commit/6ac690938f5794f0bdc74b84127bd98e4ece7fce))
* resolve subscription-bypass from the DB in the claim authz handler ([#264](https://github.com/sondresjolyst/garge-api/issues/264)) ([296ac23](https://github.com/sondresjolyst/garge-api/commit/296ac2358d72fec274f4b0d6f59950532874e03f))
* scope sensor telemetry reads to the caller's ownership window ([#249](https://github.com/sondresjolyst/garge-api/issues/249)) ([defcf71](https://github.com/sondresjolyst/garge-api/commit/defcf71d1ffab5b60ea82a8f4ef7750c4edcb684))
* scope switch telemetry reads to the caller's ownership window ([#250](https://github.com/sondresjolyst/garge-api/issues/250)) ([890b43e](https://github.com/sondresjolyst/garge-api/commit/890b43ee56a953fbed46da764daf3a694cd79af2))
* stats history 500 (UTC bounds for live-today query) ([#270](https://github.com/sondresjolyst/garge-api/issues/270)) ([6ea5f55](https://github.com/sondresjolyst/garge-api/commit/6ea5f5558157f1a544798523ceb356810d60ee21))
* surface registration field errors (e.g. username taken) ([#262](https://github.com/sondresjolyst/garge-api/issues/262)) ([df64e8a](https://github.com/sondresjolyst/garge-api/commit/df64e8a182a470056031572aa7a5a8e5c75911cb))

## [2.8.1](https://github.com/sondresjolyst/garge-api/compare/v2.8.0...v2.8.1) (2026-05-20)


### Bug Fixes

* include subscriptionId in Vipps subscription return URL ([#248](https://github.com/sondresjolyst/garge-api/issues/248)) ([1fd82c5](https://github.com/sondresjolyst/garge-api/commit/1fd82c50e0ec3f0c6369ae72f56a20eda6c6c54e))
* lower password minimum length to 8 ([#242](https://github.com/sondresjolyst/garge-api/issues/242)) ([5a65c0f](https://github.com/sondresjolyst/garge-api/commit/5a65c0ffb136b3a7d51882a5e0f98a2e8e8e8cd7))
* return JSON body when ActiveSubscriptionRequirement forbids a request ([#243](https://github.com/sondresjolyst/garge-api/issues/243)) ([df91ce6](https://github.com/sondresjolyst/garge-api/commit/df91ce662c1bac8855713eabdb7bf7b10be7455f))
* rewrite ActiveSubscriptionRequirement around Primary + AddOn capacity ([#244](https://github.com/sondresjolyst/garge-api/issues/244)) ([72021a4](https://github.com/sondresjolyst/garge-api/commit/72021a41282ee774391aad75b73129e630f9df02))

## [2.8.0](https://github.com/sondresjolyst/garge-api/compare/v2.7.0...v2.8.0) (2026-05-19)


### Features

* **electricity:** apply VAT server-side and expose spot + vatRate ([#232](https://github.com/sondresjolyst/garge-api/issues/232)) ([1f3a217](https://github.com/sondresjolyst/garge-api/commit/1f3a2171e7a80493f584d22c45680ee09588f65b))
* **sensors:** reject unsupported types in CreateSensor ([#233](https://github.com/sondresjolyst/garge-api/issues/233)) ([e34cfb4](https://github.com/sondresjolyst/garge-api/commit/e34cfb47b9a8142070d69d7830083a8a4908d94b))

## [2.7.0](https://github.com/sondresjolyst/garge-api/compare/v2.6.0...v2.7.0) (2026-05-18)


### Features

* **battery:** remove deprecated POST /api/battery-health/name endpoint ([#214](https://github.com/sondresjolyst/garge-api/issues/214)) ([71213a2](https://github.com/sondresjolyst/garge-api/commit/71213a290a7befe80b677dc6a181ab21814493ac))

## [2.6.0](https://github.com/sondresjolyst/garge-api/compare/v2.5.2...v2.6.0) (2026-05-17)


### Features

* **battery:** admin reanalyze endpoint to bypass NOTIFY/sweep wait ([#224](https://github.com/sondresjolyst/garge-api/issues/224)) ([dd43bc3](https://github.com/sondresjolyst/garge-api/commit/dd43bc3c04c7eac5f0f1157a6c5755b0fbdf7900))
* **battery:** admin reanalyze endpoint to bypass NOTIFY/sweep wait ([#224](https://github.com/sondresjolyst/garge-api/issues/224)) ([#225](https://github.com/sondresjolyst/garge-api/issues/225)) ([363e35a](https://github.com/sondresjolyst/garge-api/commit/363e35a40a50a7fad4f8e6a988cefbd3d47cb0c2))

## [2.5.2](https://github.com/sondresjolyst/garge-api/compare/v2.5.1...v2.5.2) (2026-05-17)


### Bug Fixes

* **battery:** anchor S2 slope to post-charge resting (per-cycle) ([#221](https://github.com/sondresjolyst/garge-api/issues/221)) ([fc42211](https://github.com/sondresjolyst/garge-api/commit/fc42211f549fa1920c148a8cfdb2538af4104561))
* **battery:** anchor S2 slope to post-charge resting (per-cycle) ([#221](https://github.com/sondresjolyst/garge-api/issues/221)) ([d285277](https://github.com/sondresjolyst/garge-api/commit/d28527751d13b116a31eca789bd8692f9cba5329))

## [2.5.1](https://github.com/sondresjolyst/garge-api/compare/v2.5.0...v2.5.1) (2026-05-17)


### Bug Fixes

* **battery:** drop pre-analyzer zombie BatteryHealth rows ([#216](https://github.com/sondresjolyst/garge-api/issues/216)) ([793d0b3](https://github.com/sondresjolyst/garge-api/commit/793d0b3fb6d25446ba8b549ae4f881e7b8c8b1fd))
* **battery:** drop pre-analyzer zombie BatteryHealth rows ([#216](https://github.com/sondresjolyst/garge-api/issues/216)) ([add9736](https://github.com/sondresjolyst/garge-api/commit/add973690945d0c229d864b8f7cdd1a49ae9b43b))
* **battery:** split resting median into long + short windows ([#217](https://github.com/sondresjolyst/garge-api/issues/217)) ([786de88](https://github.com/sondresjolyst/garge-api/commit/786de88ab01b548125eee2eb6fa1884e43381e5d))
* **battery:** split resting median into long + short windows ([#217](https://github.com/sondresjolyst/garge-api/issues/217)) ([c0fdcd3](https://github.com/sondresjolyst/garge-api/commit/c0fdcd374e444884ccca68f2e672fb8d62dcc383))

## [2.5.0](https://github.com/sondresjolyst/garge-api/compare/v2.4.1...v2.5.0) (2026-05-16)


### Features

* **battery:** server-side health analyzer from voltage stream ([#209](https://github.com/sondresjolyst/garge-api/issues/209)) ([ad37eff](https://github.com/sondresjolyst/garge-api/commit/ad37effcaff6ee11232e029020d4fa4340b07a42))
* **gdpr:** expand user data export for GDPR Art 15/20 compliance ([#205](https://github.com/sondresjolyst/garge-api/issues/205)) ([4d3f29b](https://github.com/sondresjolyst/garge-api/commit/4d3f29bffc68de28addcef08a4e93b4be1719656))
* **shop:** expand Description column to 2000 chars on ShopItem + Product ([#203](https://github.com/sondresjolyst/garge-api/issues/203)) ([da8e879](https://github.com/sondresjolyst/garge-api/commit/da8e879de30f4517a05f64e5482dd3291022f649))
* **shop:** photo upload for shop items, share helpers with sensor photos ([#202](https://github.com/sondresjolyst/garge-api/issues/202)) ([bacfaeb](https://github.com/sondresjolyst/garge-api/commit/bacfaeb2b575dd4de15c0e110c2651da18345126))
* **subscription:** quantity field for add-on subscriptions ([#204](https://github.com/sondresjolyst/garge-api/issues/204)) ([cc22e51](https://github.com/sondresjolyst/garge-api/commit/cc22e511f52f2ac316269460fae0a2f4629f9c5f))


### Reverts

* drop temporary IP debug logging from subscription initiate ([#207](https://github.com/sondresjolyst/garge-api/issues/207)) ([3d234ab](https://github.com/sondresjolyst/garge-api/commit/3d234abe0fabfb606b6ff20fc099d2680ff3b945))

## [2.4.1](https://github.com/sondresjolyst/garge-api/compare/v2.4.0...v2.4.1) (2026-05-10)


### Bug Fixes

* **signalr:** include admins in device ownership lists ([#197](https://github.com/sondresjolyst/garge-api/issues/197)) ([9d902ee](https://github.com/sondresjolyst/garge-api/commit/9d902eec8a73396a9c27af219b2ab8aecde7a6f7))

## [2.4.0](https://github.com/sondresjolyst/garge-api/compare/v2.3.2...v2.4.0) (2026-05-10)


### Features

* add order + subscription stats to /api/admin/stats ([#185](https://github.com/sondresjolyst/garge-api/issues/185)) ([e29a363](https://github.com/sondresjolyst/garge-api/commit/e29a363a0b1cb3e33f95b4b236805481346ad8b3))
* filter admin stats by IsTest flag ([#186](https://github.com/sondresjolyst/garge-api/issues/186)) ([3002955](https://github.com/sondresjolyst/garge-api/commit/300295567e06a59bb1c52a9458cd1363a9e996eb))
* idempotent invoice generation with webhook recovery and admin retry ([#178](https://github.com/sondresjolyst/garge-api/issues/178)) ([0b9ab67](https://github.com/sondresjolyst/garge-api/commit/0b9ab671f856c9c1eee66a362f9df93a8e045158))
* subscription invoices + activation/charge-failed emails + admin list ([#188](https://github.com/sondresjolyst/garge-api/issues/188)) ([55301e9](https://github.com/sondresjolyst/garge-api/commit/55301e9ee44253e0a552e071d6e3c0318e97d944))
* Vipps payments - subscriptions and sensor shop ([#173](https://github.com/sondresjolyst/garge-api/issues/173)) ([19e636a](https://github.com/sondresjolyst/garge-api/commit/19e636a65149e3171705b2eddaa5850ddb2d6148))
* Vipps recurring charges, invoice compliance, admin refund ([#190](https://github.com/sondresjolyst/garge-api/issues/190)) ([a4bc95c](https://github.com/sondresjolyst/garge-api/commit/a4bc95c8eab848d1a89650be0bf4649b42ea0ac0))


### Bug Fixes

* install google-chrome-stable instead of the chromium snap stub ([#180](https://github.com/sondresjolyst/garge-api/issues/180)) ([632d228](https://github.com/sondresjolyst/garge-api/commit/632d2282365507996c1232ca2642740dd0fafe5c))
* open own scope in WebPushService instead of capturing request DbContext ([#177](https://github.com/sondresjolyst/garge-api/issues/177)) ([882cbe7](https://github.com/sondresjolyst/garge-api/commit/882cbe7460de446cbe8778acc1690329b37cecea))
* recover from invoice render failures by cleaning up empty rows ([#179](https://github.com/sondresjolyst/garge-api/issues/179)) ([a8553a1](https://github.com/sondresjolyst/garge-api/commit/a8553a1ac96e80b45e4f7acc000e6e9be0fdb0dc))
* **security+gdpr:** security audit + GDPR compliance pass ([#191](https://github.com/sondresjolyst/garge-api/issues/191)) ([df0bf2c](https://github.com/sondresjolyst/garge-api/commit/df0bf2c5038590a4a8c73e677a708969e7871d0f))
* seed AppSettings + trim trailing slash on Vipps webhook URLs ([b058468](https://github.com/sondresjolyst/garge-api/commit/b058468025ccd71780b3064a31fbe560b24558fc))
* skip Nordpool fetch on startup if data already in DB ([#172](https://github.com/sondresjolyst/garge-api/issues/172)) ([8322d34](https://github.com/sondresjolyst/garge-api/commit/8322d34b1d8914d0c4f2f531ce920a003a93d6a8))
* switch VippsConfirmationUrl to unbounded text ([#187](https://github.com/sondresjolyst/garge-api/issues/187)) ([cfa59ca](https://github.com/sondresjolyst/garge-api/commit/cfa59caeb5b8d22099927218248d1e220921dfae))
* use libasound2t64 in Dockerfile ([#175](https://github.com/sondresjolyst/garge-api/issues/175)) ([3b88fd9](https://github.com/sondresjolyst/garge-api/commit/3b88fd9403544f0854f08d342e3a040d776f63d2))
* Vipps shipping-address, subscription URL length, invoice PDF rendering ([#174](https://github.com/sondresjolyst/garge-api/issues/174)) ([86a0371](https://github.com/sondresjolyst/garge-api/commit/86a0371fc893bbe134a7e79e63311b597b452334))
* webhook EF translation crash and PDF render timeout ([#181](https://github.com/sondresjolyst/garge-api/issues/181)) ([dac9498](https://github.com/sondresjolyst/garge-api/commit/dac949849b7c8742f0e689b1aee31256981b5029))

## [2.3.2](https://github.com/sondresjolyst/garge-api/compare/v2.3.1...v2.3.2) (2026-05-04)


### Bug Fixes

* only record offline notification if push was actually sent ([#160](https://github.com/sondresjolyst/garge-api/issues/160)) ([afddfb0](https://github.com/sondresjolyst/garge-api/commit/afddfb04fb8e676e31aa0d7c5d65f3bfe90118d5))

## [2.3.1](https://github.com/sondresjolyst/garge-api/compare/v2.3.0...v2.3.1) (2026-05-03)


### Bug Fixes

* log warning when VAPID config missing instead of silent 503 ([#157](https://github.com/sondresjolyst/garge-api/issues/157)) ([3693d0e](https://github.com/sondresjolyst/garge-api/commit/3693d0e971b1fba8916628414cb118cdcf78d7d3))
* regenerate AddAppSettings migration to sync model snapshot ([#156](https://github.com/sondresjolyst/garge-api/issues/156)) ([8b2e435](https://github.com/sondresjolyst/garge-api/commit/8b2e43528fd72b9d42cb598b3390c22dfce60050))

## [2.3.0](https://github.com/sondresjolyst/garge-api/compare/v2.2.2...v2.3.0) (2026-05-03)


### Features

* add app-wide settings endpoint with cookie banner toggle ([#152](https://github.com/sondresjolyst/garge-api/issues/152)) ([04e4b27](https://github.com/sondresjolyst/garge-api/commit/04e4b27041eefca650aa034773a8238a5e6ce04c))
* add Brevo email stats endpoint to admin API ([#149](https://github.com/sondresjolyst/garge-api/issues/149)) ([ab1e4f7](https://github.com/sondresjolyst/garge-api/commit/ab1e4f74021e26feab81cd1551bbc56bddd6ebf3))
* add push notification infrastructure with VAPID encryption and offline alerts ([#151](https://github.com/sondresjolyst/garge-api/issues/151)) ([30e0fc2](https://github.com/sondresjolyst/garge-api/commit/30e0fc2e3de3627214019414567c203a5f54200d))


### Bug Fixes

* replace per-controller Sanitize with shared LogSanitizer helper ([#150](https://github.com/sondresjolyst/garge-api/issues/150)) ([4742288](https://github.com/sondresjolyst/garge-api/commit/4742288f4ea757bd3af3e12a50ff7305eb95e7da))
* use ToTable().HasCheckConstraint() to silence CS0618 warning ([#153](https://github.com/sondresjolyst/garge-api/issues/153)) ([1128d30](https://github.com/sondresjolyst/garge-api/commit/1128d30c1ae699646977b6137d5cda5088b015f9))

## [2.2.2](https://github.com/sondresjolyst/garge-api/compare/v2.2.1...v2.2.2) (2026-05-02)


### Bug Fixes

* bump Dockerfile base images to .NET 10 ([#146](https://github.com/sondresjolyst/garge-api/issues/146)) ([d791f5e](https://github.com/sondresjolyst/garge-api/commit/d791f5ecce3504a23daf682f86eea6003d1b2616))
* bump LastChargedAt offset to 24h to match firmware ([#147](https://github.com/sondresjolyst/garge-api/issues/147)) ([e06ef7f](https://github.com/sondresjolyst/garge-api/commit/e06ef7fbbcedeb3a3c084920bf7f84e01f3e05d1))
* resolve build warnings (CS8981, CS8601, CS1572, CS1573) ([#144](https://github.com/sondresjolyst/garge-api/issues/144)) ([a704716](https://github.com/sondresjolyst/garge-api/commit/a70471689e12efffa263953b4050d7eaaec6b500))

## [2.2.1](https://github.com/sondresjolyst/garge-api/compare/v2.2.0...v2.2.1) (2026-05-02)


### Bug Fixes

* add webhook secret authentication for operator callbacks ([#139](https://github.com/sondresjolyst/garge-api/issues/139)) ([6626084](https://github.com/sondresjolyst/garge-api/commit/662608495167bce14dcf33d308e97f45b5f17a25))
* address security advisory GHSA-9xmw-j53q-f48j ([#138](https://github.com/sondresjolyst/garge-api/issues/138)) ([ad604b5](https://github.com/sondresjolyst/garge-api/commit/ad604b5ff9922669a012c0115e40d7e56b3e4839))

## [2.2.0](https://github.com/sondresjolyst/garge-api/compare/v2.1.0...v2.2.0) (2026-04-29)


### Features

* GDPR compliance improvements ([#132](https://github.com/sondresjolyst/garge-api/issues/132)) ([8715fc7](https://github.com/sondresjolyst/garge-api/commit/8715fc7d98236615ab7413fc701257cd0a8ced7a))


### Bug Fixes

* migrate -infinity CreatedAt values to migration run timestamp ([#131](https://github.com/sondresjolyst/garge-api/issues/131)) ([55a56a8](https://github.com/sondresjolyst/garge-api/commit/55a56a81f7edd24d73a1f5aecd2e0831216dc198))
* sanitize user ID before logging to prevent log injection ([9564291](https://github.com/sondresjolyst/garge-api/commit/9564291d1200efb532a36dae01c3c2b0fd61b35f))

## [2.1.0](https://github.com/sondresjolyst/garge-api/compare/v2.0.4...v2.1.0) (2026-04-27)


### Features

* activities ([#126](https://github.com/sondresjolyst/garge-api/issues/126)) ([22b5675](https://github.com/sondresjolyst/garge-api/commit/22b5675c7ad3a540ab54eca7b53f35f6f5db7eea))
* admin page, sensor activities, and CreatedAt tracking ([#124](https://github.com/sondresjolyst/garge-api/issues/124)) ([0902b8e](https://github.com/sondresjolyst/garge-api/commit/0902b8efa8eae55f30d845a9c88155b93d251fd6))
* **sensor:** photo upload endpoint and SensorPhoto model ([#125](https://github.com/sondresjolyst/garge-api/issues/125)) ([7c2ce1d](https://github.com/sondresjolyst/garge-api/commit/7c2ce1d7fa73ef3f084dbe31b4be36f18d800a82))

## [2.0.4](https://github.com/sondresjolyst/garge-api/compare/v2.0.3...v2.0.4) (2026-04-23)


### Bug Fixes

* **electricity:** surface NordPool warnings and refresh today+tomorrow on daily run ([8fd04f1](https://github.com/sondresjolyst/garge-api/commit/8fd04f1ac351f89972267e93017a86c378bd1435))
* **electricity:** surface NordPool warnings and refresh today+tomorrow on daily run ([#114](https://github.com/sondresjolyst/garge-api/issues/114)) ([2420724](https://github.com/sondresjolyst/garge-api/commit/24207249c7ae7aa0813043673e5f3685eb9da805))

## [2.0.3](https://github.com/sondresjolyst/garge-api/compare/v2.0.2...v2.0.3) (2026-04-21)


### Bug Fixes

* handle MM/dd/yyyy HH:mm:ss date format from NordPool API ([#111](https://github.com/sondresjolyst/garge-api/issues/111)) ([97a29bb](https://github.com/sondresjolyst/garge-api/commit/97a29bb10fdd7da86e86f0306b6ed7b3a18e8640))

## [2.0.2](https://github.com/sondresjolyst/garge-api/compare/v2.0.1...v2.0.2) (2026-04-19)


### Bug Fixes

* **electricity:** normalize date parsing to prevent timezone-dependent duplicates ([#103](https://github.com/sondresjolyst/garge-api/issues/103)) ([cf90a26](https://github.com/sondresjolyst/garge-api/commit/cf90a2614f863c415b78beb3d4bf966a7ec7e8ac))

## [2.0.1](https://github.com/sondresjolyst/garge-api/compare/v2.0.0...v2.0.1) (2026-04-19)


### Bug Fixes

* automation admin role check ([#101](https://github.com/sondresjolyst/garge-api/issues/101)) ([1d867b4](https://github.com/sondresjolyst/garge-api/commit/1d867b4ad858551dfee2284671754554f2ffa357))

## [2.0.0](https://github.com/sondresjolyst/garge-api/compare/v1.7.2...v2.0.0) (2026-04-18)


### ⚠ BREAKING CHANGES

* rename roles ([#97](https://github.com/sondresjolyst/garge-api/issues/97))

### Features

* rename roles ([#97](https://github.com/sondresjolyst/garge-api/issues/97)) ([04de8f8](https://github.com/sondresjolyst/garge-api/commit/04de8f835e68516e82b5101f830719073388976b))

## [1.7.2](https://github.com/sondresjolyst/garge-api/compare/v1.7.1...v1.7.2) (2026-04-16)


### Bug Fixes

* replace string.Equals with ToUpper comparison in SwitchesController ([#94](https://github.com/sondresjolyst/garge-api/issues/94)) ([#95](https://github.com/sondresjolyst/garge-api/issues/95)) ([18d842f](https://github.com/sondresjolyst/garge-api/commit/18d842f1143f37ce4e7c4b1e20932ad8982f82f9))

## [1.7.1](https://github.com/sondresjolyst/garge-api/compare/v1.7.0...v1.7.1) (2026-04-16)


### Bug Fixes

* **switches:** whitelist SOCKET type in GET /api/switches ([#91](https://github.com/sondresjolyst/garge-api/issues/91)) ([f765bc5](https://github.com/sondresjolyst/garge-api/commit/f765bc50e8e0556653f077c582dc55a8a4aa6a00))

## [1.7.0](https://github.com/sondresjolyst/garge-api/compare/v1.6.0...v1.7.0) (2026-04-14)


### Features

* **automations:** timed auto-off support ([#87](https://github.com/sondresjolyst/garge-api/issues/87)) ([2168185](https://github.com/sondresjolyst/garge-api/commit/2168185671bc1c8cca04974cd98a815ecd44f694))
* electricity price conditions in automations and DB price storage ([#86](https://github.com/sondresjolyst/garge-api/issues/86)) ([8908e17](https://github.com/sondresjolyst/garge-api/commit/8908e17a3731d6f7e0b496a53568bd08172a57c0))


### Bug Fixes

* return 200 null instead of 404 when switch or battery health has no data ([#88](https://github.com/sondresjolyst/garge-api/issues/88)) ([2c9ccc9](https://github.com/sondresjolyst/garge-api/commit/2c9ccc9ee54cb280348aa2062cbf39ce23960da3))
* sanitize user input before logging in ElectricityController ([890c253](https://github.com/sondresjolyst/garge-api/commit/890c2535e9d3869c3372fccd0feb0cec752dbdf0))

## [1.6.0](https://github.com/sondresjolyst/garge-api/compare/v1.5.0...v1.6.0) (2026-04-11)


### Features

* UserSensors + UserSwitches DB-based access control ([#78](https://github.com/sondresjolyst/garge-api/issues/78)) ([3f27f70](https://github.com/sondresjolyst/garge-api/commit/3f27f7015a7f5ec8eb19bf4d93fffe62356a7ddb))

## [1.5.0](https://github.com/sondresjolyst/garge-api/compare/v1.4.0...v1.5.0) (2026-04-10)


### Features

* automation improvements and user price zone preference ([#72](https://github.com/sondresjolyst/garge-api/issues/72)) ([9e49823](https://github.com/sondresjolyst/garge-api/commit/9e49823e6a32e8f72c5946626b6dc55de35b2dd1))
* daily cleanup of revoked and expired refresh tokens ([81b8d15](https://github.com/sondresjolyst/garge-api/commit/81b8d152f5de90ba1517454f6b055b43b0f9a334))
* **groups:** add vehicle grouping API ([#71](https://github.com/sondresjolyst/garge-api/issues/71)) ([81b8d15](https://github.com/sondresjolyst/garge-api/commit/81b8d152f5de90ba1517454f6b055b43b0f9a334))
* **groups:** add vehicle grouping API (models, DTOs, controller, EF migration) ([81b8d15](https://github.com/sondresjolyst/garge-api/commit/81b8d152f5de90ba1517454f6b055b43b0f9a334))
* **sensors:** add DELETE /sensors/{id}/claim endpoint to unclaim sensor from user account ([81b8d15](https://github.com/sondresjolyst/garge-api/commit/81b8d152f5de90ba1517454f6b055b43b0f9a334))


### Bug Fixes

* resolve merge conflict in MergeStaleTypeSwitchRows migration ([81b8d15](https://github.com/sondresjolyst/garge-api/commit/81b8d152f5de90ba1517454f6b055b43b0f9a334))

## [1.4.0](https://github.com/sondresjolyst/garge-api/compare/v1.3.4...v1.4.0) (2026-04-09)


### Features

* daily cleanup of revoked and expired refresh tokens ([#69](https://github.com/sondresjolyst/garge-api/issues/69)) ([76d4551](https://github.com/sondresjolyst/garge-api/commit/76d4551c9406966ef774c55af868e54d01fc7e08))


### Bug Fixes

* add Designer.cs for ReattachBatteryHealthToVoltageSensor migration ([c6570af](https://github.com/sondresjolyst/garge-api/commit/c6570af9c61f0d3b527a2742ec5162b4154297b0))
* deduplicate SOCKET switches and add unique constraint on Name ([#68](https://github.com/sondresjolyst/garge-api/issues/68)) ([4116e76](https://github.com/sondresjolyst/garge-api/commit/4116e763b0185dc709ba8e1c9190510952ce0f42))
* migrate SwitchData from stale switch-typed rows to SOCKET rows ([09c4bb8](https://github.com/sondresjolyst/garge-api/commit/09c4bb86da0f9ffee81a1a9821ff1c783c0d23d3))

## [1.3.4](https://github.com/sondresjolyst/garge-api/compare/v1.3.3...v1.3.4) (2026-04-08)


### Bug Fixes

* adjust LastChargedAt timestamp calculation in CreateBatteryHealth method ([90c7822](https://github.com/sondresjolyst/garge-api/commit/90c782220bb25d50673283fe02e857bbc6e121c4))
* remove battery sensor rows, link battery health to voltage sensor ([ecb732f](https://github.com/sondresjolyst/garge-api/commit/ecb732fb9ffe7b60858e364f903ddb3f9569f56c))

## [1.3.3](https://github.com/sondresjolyst/garge-api/compare/v1.3.2...v1.3.3) (2026-04-06)


### Performance Improvements

* sensor data performance overhaul ([#56](https://github.com/sondresjolyst/garge-api/issues/56)) ([0634323](https://github.com/sondresjolyst/garge-api/commit/063432346eda64b7d5f7ebd99d9883e59673208e))

## [1.3.2](https://github.com/sondresjolyst/garge-api/compare/v1.3.1...v1.3.2) (2026-03-27)


### Bug Fixes

* allow non-admin users to access battery health via voltage sensor role ([#47](https://github.com/sondresjolyst/garge-api/issues/47)) ([4a22081](https://github.com/sondresjolyst/garge-api/commit/4a22081d1b33d53ce5881c0f66f4cc6be7e90863))

## [1.3.1](https://github.com/sondresjolyst/garge-api/compare/v1.3.0...v1.3.1) (2026-03-26)


### Bug Fixes

* move Sanitize helper before action methods to fix broken routing ([c49936d](https://github.com/sondresjolyst/garge-api/commit/c49936d47e7217ff4e3cadb5a96304c9ce1c85ba))
* move Sanitize helper before action methods to fix broken routing ([#46](https://github.com/sondresjolyst/garge-api/issues/46)) ([692a855](https://github.com/sondresjolyst/garge-api/commit/692a85539d1052599aeb9a147d3b0229ed716686))

## [1.3.0](https://github.com/sondresjolyst/garge-api/compare/v1.2.0...v1.3.0) (2026-03-26)


### Features

* add battery health tracking with LastChargedAt ([#42](https://github.com/sondresjolyst/garge-api/issues/42)) ([349f9bb](https://github.com/sondresjolyst/garge-api/commit/349f9bb6a7ce10b84571105917febd31488f18eb))

## [1.2.0](https://github.com/sondresjolyst/garge-api/compare/v1.1.0...v1.2.0) (2025-08-12)


### Features

* switch from sendgrid to brevo ([#30](https://github.com/sondresjolyst/garge-api/issues/30)) ([7ca2e17](https://github.com/sondresjolyst/garge-api/commit/7ca2e171dd1a7d8fa6023333a7d04be013d22351))

## [1.1.0](https://github.com/sondresjolyst/garge-api/compare/v1.0.0...v1.1.0) (2025-08-10)


### Features

* automation ([#26](https://github.com/sondresjolyst/garge-api/issues/26)) ([2bdf8d2](https://github.com/sondresjolyst/garge-api/commit/2bdf8d2a84db5065ae63a63b68b840d72d7dc995))
* emqx, new mqtt structure and logging. ([#25](https://github.com/sondresjolyst/garge-api/issues/25)) ([afcb4f2](https://github.com/sondresjolyst/garge-api/commit/afcb4f2282338f9a3ee4fa3840747ff38f9d3e32))

## 1.0.0 (2025-06-27)


### ⚠ BREAKING CHANGES

* create dto for endpoints. organise model folder. change endpoints to plural. ([#14](https://github.com/sondresjolyst/garge-api/issues/14))

### Features

* add email verification ([#11](https://github.com/sondresjolyst/garge-api/issues/11)) ([d10c2d1](https://github.com/sondresjolyst/garge-api/commit/d10c2d17c32d7f570194ba8bab9a78c2e7e65525))
* add switch support ([#13](https://github.com/sondresjolyst/garge-api/issues/13)) ([b068531](https://github.com/sondresjolyst/garge-api/commit/b068531c46b04c259f0a22c4e34b41836e0a9866))
* claim sensor ([#17](https://github.com/sondresjolyst/garge-api/issues/17)) ([da7b2d7](https://github.com/sondresjolyst/garge-api/commit/da7b2d76a3b91f865713373e0dceaab3b3e086f7))
* custom name ([#20](https://github.com/sondresjolyst/garge-api/issues/20)) ([997d651](https://github.com/sondresjolyst/garge-api/commit/997d6510f2baeabefa41a4495618bd1225d41500))
* electricity ([77bac81](https://github.com/sondresjolyst/garge-api/commit/77bac810bee12f73a64558292a4b08e39fb42681))
* login and register ([1f5bee6](https://github.com/sondresjolyst/garge-api/commit/1f5bee6e93de15d61228ab5de4c6d75d515f1a10))
* paging ([#22](https://github.com/sondresjolyst/garge-api/issues/22)) ([95f1cbe](https://github.com/sondresjolyst/garge-api/commit/95f1cbe61672b28c3ba3a8264fb65bdd2c2f8db1))
* refresh token ([#16](https://github.com/sondresjolyst/garge-api/issues/16)) ([cedf629](https://github.com/sondresjolyst/garge-api/commit/cedf629fdeee6792ddb2e8f9b3d3cb97a188e242))
* reset password ([#19](https://github.com/sondresjolyst/garge-api/issues/19)) ([5ccc60a](https://github.com/sondresjolyst/garge-api/commit/5ccc60af14894907c0acdee7524a784832bdb570))
* sensors ([d59d4b8](https://github.com/sondresjolyst/garge-api/commit/d59d4b8d4603b9e63afed16b3abed3d175fdb32e))
* user specific custom sensor names ([#21](https://github.com/sondresjolyst/garge-api/issues/21)) ([0e6c6b4](https://github.com/sondresjolyst/garge-api/commit/0e6c6b48e7e11ef1645ff806b6d5b555007393fe))
* user, roles, authentication ([f95ca2a](https://github.com/sondresjolyst/garge-api/commit/f95ca2a8e84c421af3e9a9a4fcb0673c79443252))
* Userprofile ([465f090](https://github.com/sondresjolyst/garge-api/commit/465f090bc69a58d1ef40c651f9489f2fa9c26dc8))


### Code Refactoring

* create dto for endpoints. organise model folder. change endpoints to plural. ([#14](https://github.com/sondresjolyst/garge-api/issues/14)) ([f5ab62a](https://github.com/sondresjolyst/garge-api/commit/f5ab62a7f14e29f73be58171995f129690c58741))
