# Checked on real projects

SqlMigrationGuard 4.1.0 was run on 22 December 2026 over the migrations of 18 open-source .NET projects: 3,008 files, made up of 2,379 EF Core migrations and 629 SQL scripts.

## Result

| | Before the fixes | After |
|---|---|---|
| All warnings | 7,519 | 3,024 |
| Duplicate index (`SMG019`) | 3,289 | 1 |
| Unbatched update (`SMG016`) | 1,497 | 530 |
| Foreign key without index (`SMG007`) | 93 | 14 |

What was wrong:

- Migrations for different databases were compared with each other. Many projects keep one folder per database provider, so every index looked like a duplicate. Each folder now has its own history.
- An `UPDATE` or `DELETE` inside a stored procedure, function or trigger was reported, although creating a procedure does not run it. It is now reported only if the same script calls the procedure.
- Primary keys were not counted as indexes, and arguments passed by position were not read.
- Dropping an index to replace it was reported as a duplicate.
- Renaming an index was reported as breaking running apps, and `IN (SELECT * ...)` was read as `INSERT ... SELECT *`.
- EF Core column changes that only touch metadata were reported. On SQL Server that means keeping the type and nullability, for example a new default. On PostgreSQL it also covers allowing `NULL` and widening text.

Each of these has a test in `RealProjectFalseAlarmTests.cs`.

## How accurate are the remaining warnings?

80 of the 3,024 were picked at random and read next to the code. 79 were right. The other was a PostgreSQL warning on a SQL Server template script. Choosing the database with `--dialect` avoids that kind.

This was the last of three samples. The earlier ones found the index rename, `IN (SELECT * ...)` and column change cases listed above.

80 is a small sample, so expect some false alarms. Please [report them](https://github.com/pratikcghag/SqlMigrationGuard/issues).

A warning does not mean the project has a bug. Many of these apps are updated with downtime or use small databases, where the operation is harmless.

## Projects

Only files in folders with "migration" or "DbScripts" in the path were scanned.

| Project | Commit | Files |
|---|---|---|
| [DuendeSoftware/products](https://github.com/DuendeSoftware/products/tree/b40bb6102ae599399b0afee518d85373fd158a03) | `b40bb6102a` | 40 |
| [ErsatzTV/ErsatzTV](https://github.com/ErsatzTV/ErsatzTV/tree/7ce1260daacc8645f60afd19f6d64256c6df5bd6) | `7ce1260daa` | 585 |
| [Kareadita/Kavita](https://github.com/Kareadita/Kavita/tree/40032ff080376b316b4f21ad019b046e1f7efad4) | `40032ff080` | 231 |
| [LANCommander/LANCommander](https://github.com/LANCommander/LANCommander/tree/e9c380a263cb7bede72a546016bc122e0eb558a2) | `e9c380a263` | 179 |
| [Ombi-app/Ombi](https://github.com/Ombi-app/Ombi/tree/3855cacf0bc00785da32276632620cdecd78419d) | `3855cacf0b` | 112 |
| [PiranhaCMS/piranha.core](https://github.com/PiranhaCMS/piranha.core/tree/90f9636b10f9e80b2bfaf7c45daa61d01d012f5a) | `90f9636b10` | 100 |
| [Squidex/squidex](https://github.com/Squidex/squidex/tree/c20a827949f1a5bde469004505ba936b06240265) | `c20a827949` | 42 |
| [abpframework/abp](https://github.com/abpframework/abp/tree/349af0ed9585bedbc523527672a0b3016d76af5e) | `349af0ed95` | 53 |
| [bitwarden/server](https://github.com/bitwarden/server/tree/ef95bf80c4fd0f2772c7dd27364de6f4a485f3bb) | `ef95bf80c4` | 1,141 |
| [btcpayserver/btcpayserver](https://github.com/btcpayserver/btcpayserver/tree/afcbea155e772b75b4674f9ad6a75c1e73f697f4) | `afcbea155e` | 36 |
| [dotnet/eShop](https://github.com/dotnet/eShop/tree/f75cb1d7f56b6a65dbe0eb578a3e8317a542d6bd) | `f75cb1d7f5` | 11 |
| [elsa-workflows/elsa-core](https://github.com/elsa-workflows/elsa-core/tree/7340c785f683b96a7e64b401e7ee66fc6d691ff4) | `7340c785f6` | 237 |
| [jellyfin/jellyfin](https://github.com/jellyfin/jellyfin/tree/248e0dbfa8125a092f998a0a8abcf3837a030e9e) | `248e0dbfa8` | 58 |
| [loic-sharma/BaGet](https://github.com/loic-sharma/BaGet/tree/5a8502ca4e3b21acd369d4a98c2529dac2d81cfe) | `5a8502ca4e` | 25 |
| [mixcore/mix.core](https://github.com/mixcore/mix.core/tree/85331a72a3ba33a726519556d4b9d9d1539e0680) | `85331a72a3` | 25 |
| [simplcommerce/SimplCommerce](https://github.com/simplcommerce/SimplCommerce/tree/3472ba02a6f2d9b6bdca7f7fb84957176aa799dc) | `3472ba02a6` | 3 |
| [skoruba/Duende.IdentityServer.Admin](https://github.com/skoruba/Duende.IdentityServer.Admin/tree/2508dc27afaac1ea39ec55a5f1b540d607b70475) | `2508dc27af` | 104 |
| [umbraco/Umbraco-CMS](https://github.com/umbraco/Umbraco-CMS/tree/0955e6aeb2116682cfcb36e7fab36b46187568c2) | `0955e6aeb2` | 26 |

## Repeat it

```bash
sqlguard scan ./path/to/project --no-baseline --fail-on none --format json --output result.json
```
