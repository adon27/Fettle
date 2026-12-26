# Contributing

Bug reports from laptops we have not seen are the most useful thing you can send.

**Reporting a problem.** Include the laptop model, your Windows version, what Fettle said and what you expected. A saved report helps; leave the serial number out. `Fettle.exe --check <folder>` writes which readings your laptop gave and which it did not, without the serial number.

**Changing a rule.** Rules live in `src/Fettle.Core/IssueEngine.cs`. A finding must state its evidence, its rule and a next step. Add a test on each side of the limit, and explain in the pull request where the limit comes from.

**Adding a laptop model.** Upgrade limits live in `src/Fettle.Core/Data/models.json`. Use only the maker's own page for that exact model, link it in `source`, and put the date you read it in `checked`. No shops, forums or memory: a wrong entry makes someone buy the wrong part.

**Three things Fettle must not do:**
- Show a missing reading as zero. If something cannot be read, say so.
- Write to a drive in a test.
- Send data off the computer.

Run `dotnet test` before opening a pull request. Contributions are accepted under GPL-3.0-or-later, the project's licence, and you keep the copyright to your work.
