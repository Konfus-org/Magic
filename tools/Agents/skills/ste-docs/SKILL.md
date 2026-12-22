# STE docs

Write docs and code comments in ASD-STE100 Simplified Technical English (STE): short text that a reader who is not a
native speaker understands on the first read.

Do not apply it to code, identifiers, quoted text or quoted error messages.

## Steps

1. Find the reader and the purpose. Ask: "What must the reader do or know after this text?"
2. Sort each part of the text into one of two types:
   - **Procedure:** steps that the reader does, for example install, build or add a dependency.
   - **Description:** what a thing is for and how to use it.
3. Write the text with the [Rules](#rules).
4. Check each paragraph against each rule before you finish.
5. When you rewrite a text, keep each fact that the reader needs. Remove the words and facts that the reader does not
   need.

## Rules

### Content: why, not what

These rules are for docs, READMEs, doc comments and inline comments. The rules of the project for its own docs are
in [PROJECT.md](../PROJECT.md#documentation-rules).

- The reader knows the language and can read the code. Do not write what the code does.
- Write why: a decision that is not obvious, a constraint, an edge case, a rule of the project, or a quirk of the
  hardware or the platform.
- Do not make a new `.md` file or README unless the user asks.
- Do not say what it uses inside: libraries, patterns, frameworks, internal types or algorithms. Add one only if the
  reader must know it to use the thing correctly.
- Do not add fluff: no praise and no marketing words.
  - Bad: "A service that uses `HttpClient` and a retry policy built on the decorator pattern."
  - Good: "Sends an HTTP request. If the request fails, it tries again up to 3 times."

### Content: docs that stay correct

- A doc holds the architecture: what a part is for, what it takes, what it gives, and how the parts work together.
  It does not tell the flow of the code step by step.
- No volatile detail: no internal member name, file path, line number, variable name or full signature. A name that
  the reader types is permitted, such as a command, a script or a setting.
- Point to the entry point. Name the one type, interface or script where the reader starts to read the code. Do not
  tell in prose how the system works inside.
- No inventories: never list the files, modules, assets, settings or types in a folder.
- No copies of code: no member, option or default lists. Point to the code, `--help` or the settings class.
- No changelog: a doc does not say what changed. The git history does.
- A README has 150 lines or fewer: its purpose, the steps to set up and build, and the architecture.
- Docs change in the same change as the code.

### Words

- Use one word for one meaning. Use one name for one thing in all the text. Do not change between synonyms, for
  example "plugin", "module" and "extension" for the same thing.
- Use simple, common words. Do not use a word from the left column of the [Word table](#word-table).
- Technical names are permitted: type names, method names, file names, commands and product names. Write them exactly
  as in the code, in backticks.
- Do not make a cluster of more than 3 nouns. Break it up with "of", "for" or a short clause.
  - Bad: "database connection pool timeout value"
  - Good: "the timeout value for the database connection pool"
- Use articles ("a", "an", "the") and "this" or "these". Do not remove words to make a text shorter.
- In a rule, use "must", "do not" and "can". Do not use "should", "may" or "might".

### Verbs

- Use the active voice. Name who or what does the action. Do not use the passive voice in a procedure. In a
  description, use it only when the actor is not known or not important.
- Use only simple tenses: present, past, future ("will"), and the imperative.
- Do not use "-ing" forms as verbs or nouns, except in technical names.
  - Bad: "After loading the file, the method starts parsing."
  - Good: "After the method loads the file, it starts to parse the data."
- Do not hide a verb in a noun.
  - Bad: "Perform the registration of the service."
  - Good: "Register the service."

### Sentences

- A sentence in a procedure has **20 words or fewer**.
- A sentence in a description has **25 words or fewer**.
- Write one topic in each sentence.
- Use a vertical list in place of a long sentence with many items or clauses.
- Do not use semicolons. Make two sentences.

### Procedures

- Write each instruction as a command: "Run the tests."
- Write one instruction in each step. Put two actions in one step only if the reader must do them at the same time.
- Put the condition before the instruction: "If the build fails, delete the `obj` folder."
- Number the steps. Put each step on its own line.
- If the reader must see a result, write it in a separate sentence after the step: "The output shows
  `Build succeeded`."

### Descriptions

- Write what the thing is for first. Then write how to use it.
- Write one topic in each paragraph.
- A paragraph has **6 sentences or fewer**.
- Use headings to separate topics. Make the headings short and specific.

### Warnings and cautions

- Start with a short, clear command. Then give the risk in a separate sentence.
  - Good: "Do not change a `List<T>` in a `foreach` loop over that list. The loop throws an
    `InvalidOperationException`."
- Use `> **Warning:**` for a risk of lost data or a crash. Use `> **Note:**` for other important information.

### When to break a rule

Break a rule only if the STE text is wrong or not clear, for example a quoted error message or a code identifier with
"-ing" in it. Do not break a rule only to make the text sound more natural.

## Word table

This is not the full STE dictionary. Use the simple word on the right. If a word is not in the table, use the most
simple and common word that has the correct meaning.

| Do not use | Use |
| --- | --- |
| utilize, leverage, employ | use |
| ensure, verify | make sure |
| in order to | to |
| prior to | before |
| subsequently, thereafter | then, after |
| commence, initiate | start |
| terminate, cease | stop |
| facilitate | help, let |
| approximately | about |
| sufficient | enough |
| additional | more |
| numerous | many |
| require | need, must |
| obtain, retrieve | get |
| perform, execute (as general verbs) | do, run |
| in the event that | if |
| due to the fact that | because |
| at this point in time | now |
| a number of | some, many |
| in addition | also |
| e.g., i.e. | for example, that is |
| simply, just, easily, obviously | (remove) |
| leverages the power of, seamlessly, robust, powerful | (remove) |

## Code comments

- Write a doc comment only on public API, shared code and an interface that is not simple. Write none on a private
  member, a plain property or a member that explains itself.
- An inline comment is one or two short sentences.
- When you change code, change or delete each comment beside it that is no longer true. Never leave code in a
  comment.

Write a limit, such as one for performance or threads, as a clear rule: "Do not allocate here. This method runs in
a hot loop."

### XML doc comments

- `<summary>`: one sentence, 25 words or fewer. Say what the member does. Start with a verb for a method ("Reads the
  file from disk.") and with a noun phrase or verb for a type ("Sends email messages to one or more recipients.").
- Do not say what the member uses inside. Do not repeat the member name.
- `<param>` and `<returns>`: a short phrase. Say what the value is, not its type.
- `<remarks>`: use it only when the reader needs more than the summary to use the member. Say why there. Follow the
  rules for descriptions.
- `<exception>`: start with "If": "If `path` is empty."

### Inline comments

- Follow the rules for descriptions.
- Start a `TODO` or `HACK` comment with the tag. Then write one sentence about the problem.

## Diagrams

Use a diagram when it shows a flow, a sequence, states or a structure better than text.

- Write it as Mermaid in a `mermaid` code block. Do not draw a diagram with ASCII characters.
- Use `flowchart` for a flow or a structure, `sequenceDiagram` for messages between parts, and `stateDiagram-v2` for
  states.
- Keep each label to a few words in STE. Use the names from the code.
- Keep a diagram to about 12 nodes. Split a larger one.
- Use `flowchart TD` (top to bottom) when the flow has more than 4 nodes.
- Do not put subgraphs side by side. Stack them from top to bottom.
- Write one sentence before the diagram that says what it shows.

The reader must be able to open each diagram at full size:

1. If your tool can show a diagram that the reader can expand or zoom, use it.
2. If not, also write the diagram to an HTML file that loads Mermaid, and give the reader the file path. Put the
   file in a temporary folder, not in the repository.
3. In a document in the repository, use only the `mermaid` code block. The document viewer shows it.
