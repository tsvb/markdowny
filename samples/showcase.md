---
title: markdowny showcase
---

# markdowny showcase

A sample document for trying the editor. Open the **outline** with `Ctrl+Shift+O` and the
**preview** with `Ctrl+Shift+P`.

## Text

Plain text with **bold**, *italic*, ***both***, ~~strikethrough~~ and `inline code`.
Links look like [CommonMark](https://commonmark.org/help/) and autolinks like https://example.com.

> A blockquote.
>
> > A nested quote.

## Lists

- Press Enter at the end of an item to continue the list
- Press Enter on an empty item to end the list
  - Tab and Shift+Tab indent and outdent items
  - Nested items work too

1. Numbered lists
2. Continue with the next number

- [x] Task lists
- [ ] Toggle with `Ctrl+Shift+9`

## Code

```csharp
var greeting = "Hello, markdowny";
Console.WriteLine(greeting);
```

## Table

| Shortcut     | Action        |
| ------------ | ------------- |
| Ctrl+B       | Bold          |
| Ctrl+I       | Italic        |
| Ctrl+K       | Link          |
| Ctrl+1 to 6  | Heading level |

## Footnotes

markdowny renders GitHub-flavored Markdown with Markdig.[^1]

[^1]: Including tables, task lists, footnotes, and front matter.

---

The end.
