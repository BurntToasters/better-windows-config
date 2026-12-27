/**
 * The tokenizer of the writer guards (check-registry-writer.js, check-policy-writer.js, check-scm-writer.js,
 * check-task-writer.js).
 *
 * It tells code from comments and from the text of strings, so a guard matches a call and not a sentence about it.
 * It is no compiler: it knows only the forms that can move the border between code and text. A form it reads wrong
 * hides all code up to the next quote, so docs/failure-modes/quality-gate.md (SG-6 to SG-9) lists each one, and every
 * guard has a fixture for it.
 *
 * Both functions return { code, withStrings, literals, comments } with the offsets and line ends of the source:
 *   code         comments and the text of strings are blank. The code in the holes of an interpolated string stays.
 *   withStrings  only the comments are blank.
 *   literals     { text, offset, end, prefix } of each string. offset is where the string starts, with its prefix ("$",
 *                "@", "$@" or "$$"; "" for a script), and end is the offset after it. A C# raw string has raw: true.
 *   comments     { offset, end } of each comment.
 */

function blankRange(characters, start, end) {
  for (let index = start; index < end; index += 1) {
    if (characters[index] !== "\n" && characters[index] !== "\r") {
      characters[index] = " ";
    }
  }
}

function endOfLine(source, index) {
  const newline = source.indexOf("\n", index);
  return newline < 0 ? source.length : newline;
}

function runLength(source, index, character) {
  let length = 0;
  while (source[index + length] === character) {
    length += 1;
  }
  return length;
}

/** The 1-based line of an offset. */
export function lineOf(source, offset) {
  let line = 1;
  for (let position = 0; position < offset && position < source.length; position += 1) {
    if (source[position] === "\n") {
      line += 1;
    }
  }
  return line;
}

export function tokenizeCSharp(source) {
  const code = source.split("");
  const withStrings = source.split("");
  const literals = [];
  const comments = [];

  const blankComment = (start, end) => {
    comments.push({ offset: start, end });
    blankRange(code, start, end);
    blankRange(withStrings, start, end);
  };

  // Walks code up to the end of the source, or up to the brace that closes the hole of an interpolated string.
  // Returns the index of that brace.
  const walk = (start, inHole) => {
    let index = start;
    let depth = 0;
    while (index < source.length) {
      const character = source[index];
      if (character === "/" && source[index + 1] === "/") {
        const end = endOfLine(source, index);
        blankComment(index, end);
        index = end;
        continue;
      }
      if (character === "/" && source[index + 1] === "*") {
        const close = source.indexOf("*/", index + 2);
        const end = close < 0 ? source.length : close + 2;
        blankComment(index, end);
        index = end;
        continue;
      }
      // A directive takes the whole line, and a quote in it starts nothing ("#region The user's keys"). The condition of
      // an #if stays readable, because a guard looks at it. The free text of the others is no code.
      if (character === "#" && !inHole && source.slice(source.lastIndexOf("\n", index - 1) + 1, index).trim() === "") {
        const end = endOfLine(source, index);
        const directive = source.slice(index, end);
        const comment = directive.indexOf("//");
        if (!/^#\s*(?:if|elif|else|endif|define|undef)\b/.test(directive)) {
          blankRange(code, index, end);
        } else if (comment >= 0) {
          blankComment(index + comment, end);
        }
        index = end;
        continue;
      }
      const stringEnd = readString(index);
      if (stringEnd > index) {
        index = stringEnd;
        continue;
      }
      if (character === "'") {
        // A character literal ends on its line. An apostrophe without a partner is text, for one in a disabled #if block.
        const literal = /^'(?:\\[^\r\n]|[^'\\\r\n])+'/.exec(source.slice(index, index + 16));
        const end = index + (literal?.[0].length ?? 1);
        blankRange(code, index, end);
        index = end;
        continue;
      }
      if (inHole && depth === 0) {
        if (character === "}") {
          return index;
        }
        // The width and the format of a hole ({value,10:yyyy'-'MM}) are text. "::" is a qualified name.
        const qualified = character === ":" && (source[index + 1] === ":" || source[index - 1] === ":");
        if (character === "," || (character === ":" && !qualified)) {
          const close = source.indexOf("}", index);
          const end = close < 0 ? source.length : close;
          blankRange(code, index, end);
          index = end;
          continue;
        }
      }
      if ("([{".includes(character)) {
        depth += 1;
      } else if (")]}".includes(character)) {
        depth -= 1;
      }
      index += 1;
    }
    return source.length;
  };

  // Reads the string that starts at start, with the code in its holes. Returns the index after it, or start when no
  // string starts there.
  const readString = (start) => {
    const prefix = /^[$@]*(?=")/.exec(source.slice(start, start + 8))?.[0];
    if (prefix === undefined || !/^(?:\$*|@|\$@|@\$)$/.test(prefix)) {
      return start;
    }
    const dollars = prefix.split("$").length - 1;
    const verbatim = prefix.includes("@");
    const quotes = runLength(source, start + prefix.length, '"');
    const raw = !verbatim && quotes >= 3;
    const literal = { text: "", offset: start, end: start, prefix, raw };
    literals.push(literal);

    const textStart = start + prefix.length + (raw ? quotes : 1);
    // Prefix and opening quotes are blank too.
    let textFrom = start;
    let index = textStart;
    const finish = (textEnd, end) => {
      literal.text = source.slice(textStart, textEnd);
      literal.end = end;
      if (verbatim) {
        literal.text = literal.text.replaceAll('""', '"');
      }
      blankRange(code, textFrom, end);
      return end;
    };

    while (index < source.length) {
      const character = source[index];
      if (character === '"') {
        const run = runLength(source, index, '"');
        if (raw) {
          if (run >= quotes) {
            return finish(index, index + run);
          }
          index += run;
          continue;
        }
        if (verbatim && run >= 2) {
          index += 2;
          continue;
        }
        return finish(index, index + 1);
      }
      if (!raw && !verbatim && character === "\\") {
        index += 2;
        continue;
      }
      if (dollars > 0 && character === "{") {
        // A raw string opens a hole with as many braces as it has dollar signs. Elsewhere "{{" is a brace.
        const run = runLength(source, index, "{");
        const opens = raw ? run >= dollars : run % 2 === 1;
        index += run;
        if (opens) {
          blankRange(code, textFrom, index);
          index = walk(index, true);
          textFrom = index;
          index += raw ? dollars : 1;
        }
        continue;
      }
      index += 1;
    }
    return finish(source.length, source.length);
  };

  walk(0, false);
  literals.sort((left, right) => left.offset - right.offset);
  return { code: code.join(""), withStrings: withStrings.join(""), literals, comments };
}

// A JavaScript slash starts a regular expression after one of these, and divides after a value.
const REGEX_BEFORE = /(?:^|[(,=:[!&|?{};+\-*%<>~^]|\b(?:return|typeof|case|in|of|do|else|void|delete|throw|new|yield|await))$/;
const REGEX_LITERAL = /\/(?![*/])(?:\\[^\r\n]|\[(?:\\[^\r\n]|[^\]\\\r\n])*\]|[^/\\[\r\n])+\//y;

/** kind is "js", "ps1" or "bat". */
export function tokenizeScript(source, kind) {
  const isJs = kind === "js";
  const isPowerShell = kind === "ps1";
  // A batch REM line or :: label comment is blanked before the walk. Blanking keeps every offset and line number.
  if (kind === "bat") {
    source = source.replace(/^[ \t]*(?:rem(?=\s|$)|::)[^\r\n]*/gim, (line) => " ".repeat(line.length));
  }
  const code = source.split("");
  const withStrings = source.split("");
  const literals = [];
  const comments = [];

  const blankComment = (start, end) => {
    comments.push({ offset: start, end });
    blankRange(code, start, end);
    blankRange(withStrings, start, end);
  };
  const addLiteral = (offset, textStart, textEnd, end) => {
    literals.push({ text: source.slice(textStart, Math.max(textStart, textEnd)), offset, end, prefix: "" });
    blankRange(code, offset, end);
    return end;
  };

  const walk = (start, inHole) => {
    let index = start;
    let depth = 0;
    while (index < source.length) {
      const character = source[index];
      if (isJs ? source.startsWith("//", index) : isPowerShell && character === "#") {
        const end = endOfLine(source, index);
        blankComment(index, end);
        index = end;
        continue;
      }
      if (isJs ? source.startsWith("/*", index) : isPowerShell && source.startsWith("<#", index)) {
        const close = source.indexOf(isJs ? "*/" : "#>", index + 2);
        const end = close < 0 ? source.length : close + 2;
        blankComment(index, end);
        index = end;
        continue;
      }
      if (isJs && character === "/" && REGEX_BEFORE.test(code.slice(Math.max(0, index - 200), index).join("").trimEnd())) {
        REGEX_LITERAL.lastIndex = index;
        const expression = REGEX_LITERAL.exec(source);
        if (expression !== null) {
          index += expression[0].length;
          continue;
        }
      }
      if (isPowerShell) {
        // A here-string ends only at a quote and @ at the start of a line, so quotes inside it are text.
        const open = /^@(['"])[ \t]*\r?\n/.exec(source.slice(index, index + 80));
        if (open !== null) {
          const textStart = index + open[0].length;
          const close = source.slice(textStart - 1).search(open[1] === "'" ? /\n'@/ : /\n"@/);
          const textEnd = close < 0 ? source.length : textStart - 1 + close;
          index = addLiteral(index, textStart, textEnd, Math.min(textEnd + 3, source.length));
          continue;
        }
        if (character === "`") {
          index += 2;
          continue;
        }
      }
      if (character === '"' || (character === "'" && kind !== "bat")) {
        // JavaScript escapes with a backslash, PowerShell with a backtick in double quotes. A doubled quote is a quote
        // in PowerShell. A batch string has no escape.
        const escape = isJs ? "\\" : isPowerShell && character === '"' ? "`" : null;
        const end = endOfQuoted(source, index, character, escape, isPowerShell);
        index = addLiteral(index, index + 1, end - 1, end);
        continue;
      }
      if (isJs && character === "`") {
        index = readTemplate(index);
        continue;
      }
      if (character === "{") {
        depth += 1;
      } else if (character === "}") {
        if (inHole && depth === 0) {
          return index;
        }
        depth -= 1;
      }
      index += 1;
    }
    return source.length;
  };

  const readTemplate = (start) => {
    const literal = { text: "", offset: start, end: start, prefix: "" };
    literals.push(literal);
    let textFrom = start;
    let index = start + 1;
    while (index < source.length && source[index] !== "`") {
      if (source[index] === "\\") {
        index += 2;
      } else if (source.startsWith("${", index)) {
        blankRange(code, textFrom, index + 2);
        index = walk(index + 2, true);
        textFrom = index;
        index += 1;
      } else {
        index += 1;
      }
    }
    const end = Math.min(index + 1, source.length);
    literal.text = source.slice(start + 1, Math.min(index, source.length));
    literal.end = end;
    blankRange(code, textFrom, end);
    return end;
  };

  walk(0, false);
  literals.sort((left, right) => left.offset - right.offset);
  return { code: code.join(""), withStrings: withStrings.join(""), literals, comments };
}

// The index after the string that starts at start.
function endOfQuoted(source, start, quote, escape, doubles) {
  let index = start + 1;
  while (index < source.length) {
    if (escape !== null && source[index] === escape) {
      index += 2;
      continue;
    }
    if (source[index] === quote) {
      if (doubles && source[index + 1] === quote) {
        index += 2;
        continue;
      }
      return index + 1;
    }
    index += 1;
  }
  return source.length;
}
