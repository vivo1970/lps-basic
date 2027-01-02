"""Minimal INI reader: [sections], key = value, full-line comments with ; or #.

Remembers line numbers and reports malformed lines, settings outside a section, repeated settings and
(after the program has asked for every name it knows) unknown sections and settings with a
"did you mean" suggestion. Same rules and messages as the Windows and Android editions.
"""

_INVALID = "\0invalid"
# sections renamed after 0.1.0: files written by older versions keep working
OLD_SECTION_NAMES = {"ftp": "FTP server", "dhcp": "DHCP server"}
# settings renamed after 0.3.0 ("section.old key" -> new key); the upgrade of the settings file writes the new name
OLD_KEY_NAMES = {"source.folder": "location"}


class IniFile:
    def __init__(self):
        self._data = {}          # section(lower) -> {key(lower): value}
        self._key_lines = {}     # "section.key"(lower) -> line
        self._key_names = {}     # "section.key"(lower) -> key as written
        self._section_lines = {}  # section(lower) -> line
        self._section_names = {}  # section(lower) -> name as written
        self._used = set()
        self._known = {}         # section(lower) -> (name as asked, [keys as asked])
        self._problems = []      # (line, text, section, key, code): section/key None when the line has none
        self._renamed = {}       # "section.key"(lower) -> the old name it was written with

    def entries(self):
        """(section, key, value) of every setting, in file order (sections under their current names)."""
        result = []
        for ident, _ in sorted(self._key_lines.items(), key=lambda kv: kv[1]):
            sec, _, key = ident.rpartition(".")
            result.append((self._section_names.get(sec, sec), self._key_names[ident], self._data[sec][key]))
        return result

    @staticmethod
    def parse(text):
        ini = IniFile()
        section = None
        lines = text.replace("\r\n", "\n").replace("\r", "\n").split("\n")
        for i, raw in enumerate(lines):
            no = i + 1
            line = raw.strip()
            if i == 0 and line.startswith("\ufeff"):
                line = line[1:].strip()
            if not line or line[0] in ";#":
                continue
            if line[0] == "[":
                if line[-1] != "]":
                    ini._problems.append((no, "'%s' is not a valid section name (expected [Name])." % line, None, None,
                                          "syntax"))
                    section = _INVALID
                    continue
                section = line[1:-1].strip()
                section = OLD_SECTION_NAMES.get(section.lower(), section)
                low = section.lower()
                if low in ini._section_lines:
                    ini._problems.append((no, "section [%s] appears again (first on line %d); keep one."
                                          % (section, ini._section_lines[low]), section, None, "duplicate"))
                else:
                    ini._section_lines[low] = no
                    ini._section_names[low] = section
                continue
            eq = line.find("=")
            if eq <= 0:
                ini._problems.append((no, "'%s' is not a setting (expected name = value)." % _shorten(line), None, None,
                                      "syntax"))
                continue
            key = line[:eq].strip()
            old_key = None
            if section not in (None, _INVALID):
                new_key = OLD_KEY_NAMES.get(section.lower() + "." + key.lower())
                if new_key:
                    old_key, key = key, new_key
            value = line[eq + 1:].strip()
            if len(value) >= 2 and value[0] == '"' and value[-1] == '"':
                value = value[1:-1]
            if section is None:
                ini._problems.append((no, "'%s' is before the first [section]." % key, None, key, "syntax"))
                continue
            if section == _INVALID:
                continue
            sec = ini._data.setdefault(section.lower(), {})
            ident = section.lower() + "." + key.lower()
            if key.lower() in sec:
                first = old_key or ini._renamed.get(ident)
                if first:
                    ini._problems.append((no, "[%s] %s and its old name %s are both set (lines %d and %d); keep only %s."
                                          % (section, key, first, ini._key_lines[ident], no, key), section, key,
                                          "duplicate"))
                else:
                    ini._problems.append((no, "[%s] %s appears again (first on line %d); keep one."
                                          % (section, key, ini._key_lines[ident]), section, key, "duplicate"))
                continue
            if old_key:
                ini._renamed[ident] = old_key
            sec[key.lower()] = value
            ini._key_lines[ident] = no
            ini._key_names[ident] = key
        return ini

    def get(self, section, key):
        """Value of a setting, or None when absent. Every name asked for becomes a known name."""
        name, keys = self._known.setdefault(section.lower(), (section, []))
        if key not in keys:
            keys.append(key)
        sec = self._data.get(section.lower())
        if sec is not None and key.lower() in sec:
            self._used.add(section.lower() + "." + key.lower())
            return sec[key.lower()]
        return None

    def line(self, section, key):
        """Line number of a setting, 0 if absent."""
        return self._key_lines.get(section.lower() + "." + key.lower(), 0)

    def problems(self):
        """Structural problems plus unknown sections and settings, each with its line number, in file order."""
        return [(line, text) for line, text, _, _, _ in self.problem_details()]

    def problem_details(self):
        """problems() with what each one is about: (line, text, section, key, code); section and key are None when
        the line has none; code is syntax, duplicate or unknown."""
        result = list(self._problems)
        known_sections = [n for (n, _) in self._known.values()]
        for low, no in self._section_lines.items():
            if low in self._known:
                continue
            result.append((no, "unknown section [%s]%s." % (
                self._section_names[low], _suggest(self._section_names[low], known_sections, "[", "]")),
                self._section_names[low], None, "unknown"))
        for low, sec in self._data.items():
            if low not in self._known:
                continue  # already reported as unknown section
            keys = self._known[low][1]
            for k in sec:
                ident = low + "." + k
                if ident in self._used:
                    continue
                result.append((self._key_lines[ident], "unknown setting '%s' in [%s]%s." % (
                    self._key_names[ident], self._section_names[low], _suggest(self._key_names[ident], keys, "", "")),
                    self._section_names[low], self._key_names[ident], "unknown"))
        result.sort(key=lambda p: p[0])
        return result


def _shorten(s):
    return s[:40] + "..." if len(s) > 40 else s


def _suggest(wrong, candidates, pre, post):
    best, best_d = None, None
    for c in candidates:
        d = _distance(wrong.lower(), c.lower())
        if best_d is None or d < best_d:
            best, best_d = c, d
    if best is None or best_d > max(2, len(wrong) // 3):
        return ""
    return " (did you mean %s%s%s?)" % (pre, best, post)


def _distance(a, b):
    prev = list(range(len(b) + 1))
    for i in range(1, len(a) + 1):
        cur = [i] + [0] * len(b)
        for j in range(1, len(b) + 1):
            cur[j] = min(prev[j] + 1, cur[j - 1] + 1, prev[j - 1] + (0 if a[i - 1] == b[j - 1] else 1))
        prev = cur
    return prev[len(b)]
