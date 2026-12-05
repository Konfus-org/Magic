# STE docs

Write docs and code comments in ASD-STE100 Simplified Technical English (STE): short text that a reader who is not a
native speaker understands on the first read.

Do not apply it to code, identifiers, quoted text or quoted error messages.

The examples in this skill are generic. Do not copy their names or facts into real docs. Get names and facts only
from the real code.

## Steps

1. Find the reader and the purpose. Ask: "What must the reader do or know after this text?"
2. Sort each part of the text into one of two types:
   - **Procedure:** steps that the reader does, for example install, build or add a dependency.
   - **Description:** what a thing does and how to use it.
3. Write the text with the [Rules](#rules).
4. Check each paragraph against each rule before you finish.
5. When you rewrite a text, keep each fact that the reader needs. Remove the words and facts that the reader does not
   need.

## Rules

### Content: what it does, not what it uses

- Say what the thing does and how to use it. This is the most important rule.
- Do not say what it uses inside: libraries, patterns, frameworks, internal types or algorithms. Add one only if the
  reader must know it to use the thing correctly.
- Do not add fluff: no praise, no marketing words, no history.
  - Bad: "A service that uses `HttpClient` and a retry policy built on the decorator pattern."
  - Good: "Sends an HTTP request. If the request fails, it tries again up to 3 times."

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

- Write what the thing does first. Then write how to use it.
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

A `<summary>` says what the member does. A remark or an inline comment says why.

### XML doc comments

- `<summary>`: one sentence, 25 words or fewer. Say what the member does. Start with a verb for a method ("Reads the
  file from disk.") and with a noun phrase or verb for a type ("Sends email messages to one or more recipients.").
- Do not say what the member uses inside. Do not repeat the member name. Do not describe the code line by line.
- `<param>` and `<returns>`: a short phrase. Say what the value is, not its type.
- `<remarks>`: use it only when the reader needs more than the summary to use the member. Say why there. Follow the
  rules for descriptions.
- `<exception>`: start with "If": "If `path` is empty."
- Write a limit for performance or threads as a clear rule: "Do not call this method from more than one thread at a
  time."

### Inline comments

- Write a comment only when the code does not show the reason. Say why, not what.
- Write one or two short sentences. Follow the rules for descriptions.
- Write a limit as a clear rule: "Do not allocate here. This method runs in a hot loop."
- Start a `TODO` or `HACK` comment with the tag. Then write one sentence about the problem.

## Diagrams

Use a diagram when it shows a flow, a sequence, states or a structure better than text.

- Write it as Mermaid in a `mermaid` code block. Do not draw a diagram with ASCII characters.
- Use `flowchart` for a flow or a structure, `sequenceDiagram` for messages between parts, and `stateDiagram-v2` for
  states.
- Keep each label to a few words in STE. Use the names from the code.
- Keep a diagram to about 12 nodes. Split a larger one.
- Use `flowchart TD` (top to bottom) when the flow has more than 4 nodes. A wide `LR` diagram shrinks to fit the
  page, and then the reader cannot read the labels.
- Do not put subgraphs side by side. Stack them from top to bottom.
- Write one sentence before the diagram that says what it shows.

The reader must be able to open each diagram at full size:

1. If your tool can show a diagram that the reader can expand or zoom, use it.
2. If not, also write the diagram to an HTML file that loads Mermaid, and give the reader the file path. Put the
   file in a temporary folder, not in the repository.
3. In a document in the repository, use only the `mermaid` code block. The document viewer shows it.
