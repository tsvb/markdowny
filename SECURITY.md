# Security

markdowny opens Markdown files from anywhere, and its preview renders the HTML inside them, so a
file you didn't write should never be able to run code, read your files, or reach other computers.
If you find a way it can, please report it privately rather than in a public issue.

## Reporting a vulnerability

Use **Report a vulnerability** on the repository's **Security** tab
(GitHub private vulnerability reporting). Include:

- the markdowny version (in the release zip's name, or Markdowny.exe's Properties > Details) and
  whether it's x64 or ARM64;
- your Windows version and build;
- a Markdown file or steps that show the problem.

You'll get a reply within a week. Fixes are released as a new version, and the report is credited
in the release notes unless you'd rather it weren't.

## Supported versions

Only the latest release gets security fixes.

## What's in scope

- The preview or an exported HTML page running script, opening a program or web page by itself,
  or loading files from outside the document's folder or from another computer.
- Saving that loses or changes text the user didn't change.
- The single-instance handoff between markdowny processes accepting files from another user.
