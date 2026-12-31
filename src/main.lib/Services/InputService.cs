using PKISharp.WACS.Configuration.Arguments;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PKISharp.WACS.Services
{
    public class InputService(MainArguments arguments, ISettings settings, ILogService log) : IInputService
    {
        private const string _cancelCommand = "C";
        private bool _dirty;

        private void Validate(string what)
        {
            if (arguments.Renew && !arguments.Test)
            {
                throw new Exception($"User input '{what}' should not be needed in --renew mode.");
            }
        }

        public void CreateSpace()
        {
            if (log.Dirty || _dirty)
            {
                log.Dirty = false;
                _dirty = false;
                WriteLine();
            }
        }

        private void WriteLine(string? text = "", ConsoleColor? color = null)
        {
            text ??= "";
            var size = -1;
            if (!Console.IsOutputRedirected)
            {
                size = Console.WindowWidth - 1;
                if (size != Console.CursorLeft + 1)
                {
                    size -= Console.CursorLeft;
                }
                if (size < text.Length)
                {
                    size = Console.WindowWidth + size;
                }
            }
            if (size < 0)
            {
                size = text.Length;
            }
            Write($"{text.PadRight(size)}\n", color);
        }

        internal static bool SupportsVT100() => !OperatingSystem.IsWindows() || Environment.OSVersion.Version.Major >= 10;
        internal const string Green = "\u001b[32m";
        internal const string Black = "\u001b[40m";
        internal const string Reset = "\u001b[0m";

        private void Write(string? text = "", ConsoleColor? color = null)
        {
            text = LogSanitizer.Text(text ?? "", Green, Reset);
            if (color != null)
            {
                Console.ForegroundColor = color.Value;
            }
            if (SupportsVT100() && settings.UI?.Color?.Background == "black")
            {
                text = $"{Black}{text}{Reset}";
            }
            Console.Write(text);
            Console.ResetColor();
        }

        public Task<bool> Continue(string message = "Press <Space> to continue...")
        {
            Validate(message);
            CreateSpace();
            Write($" {message} ");
            while (true)
            {
                var response = Console.ReadKey(true);
                switch (response.Key)
                {
                    case ConsoleKey.Spacebar:
                        Console.SetCursorPosition(0, Console.CursorTop);
                        Console.Write(new string(' ', Console.WindowWidth));
                        Console.SetCursorPosition(0, Console.CursorTop);
                        return Task.FromResult(true);
                }
            }
        }

        public Task<bool> Wait(string message = "Press <Enter> to continue...")
        {
            Validate(message);
            CreateSpace();
            Write($" {message} ");
            while (true)
            {
                var response = Console.ReadKey(true);
                switch (response.Key)
                {
                    case ConsoleKey.Enter:
                        WriteLine();
                        WriteLine();
                        return Task.FromResult(true);
                    case ConsoleKey.Escape:
                        WriteLine();
                        WriteLine();
                        return Task.FromResult(false);
                    default:
                        log.Verbose("Unexpected key {key} pressed", response.Key);
                        continue;
                }
            }
        }

        public void Show(string? label, string? value, int level = 0)
        {
            var offset = 0;
            var hasLabel = !string.IsNullOrEmpty(label);
            if (hasLabel)
            {
                if (level > 0)
                {
                    label = new string(' ', (level * 2) + 1) + $"- {label}";
                } 
                else
                {
                    label = ' ' + label; 
                }
                offset = Math.Max(20, label!.Length + 1);
                Write(label, ConsoleColor.White);
            }

            if (!string.IsNullOrWhiteSpace(value))
            {
                if (hasLabel)
                {
                    Write(":");
                }
                WriteMultiline(offset, value);
            }
            else
            {
                if (!Console.IsOutputRedirected)
                {
                    Console.SetCursorPosition(15, Console.CursorTop);
                }
                WriteLine($"-----------------------------------------------------------------");
            }

            _dirty = true;
        }

        private void WriteMultiline(int startPos, string value)
        {
            var step = 79 - startPos;
            var sentences = value.Split('\n');
            foreach (var sentence in sentences)
            {
                var pos = 0;
                var words = sentence.Split(' ');
                while (pos < words.Length)
                {
                    var line = "";
                    if (words[pos].Length + 1 >= step)
                    {
                        line = words[pos++];
                    }
                    else
                    {
                        while (pos < words.Length && line.Length + words[pos].Length + 1 < step)
                        {
                            line += words[pos++] + " ";
                        }
                    }
                    if (!Console.IsOutputRedirected)
                    {
                        Console.SetCursorPosition(startPos, Console.CursorTop);
                    }
                    WriteLine($" {line.TrimEnd()}");
                }
            }
        }

        public async Task<int?> RequestInt(string what)
        {
            var str = await RequestString(what);
            if (int.TryParse(str, out var ret))
            {
                return ret;
            }
            else
            {
                log.Warning("Invalid number: {ret}", str);
                return null;
            }
        }

        /// <summary>
        /// Shared by RequestString and RequestPassword
        /// </summary>
        /// <param name="what"></param>
        private void RenderRequest(string what)
        {
            CreateSpace();
            Write($" {what}: ", ConsoleColor.Green);
        }

        public Task<string> RequestString(string what, bool multiline = false)
        {
            Validate(what);
            RenderRequest(what);

            // Copied from http://stackoverflow.com/a/16638000
            var bufferSize = 16384;
            var inputStream = Console.OpenStandardInput(bufferSize);
            Console.SetIn(new StreamReader(inputStream, Console.InputEncoding, false, bufferSize));
            var ret = new StringBuilder();
            do
            {
                var line = Console.ReadLine();
                if (string.IsNullOrWhiteSpace(line))
                {
                    break;
                }
                ret.AppendLine(line);
            }
            while (multiline);

            var answer = ret.ToString();
            if (string.IsNullOrWhiteSpace(answer))
            {
                if (!Console.IsOutputRedirected)
                {
                    var targetTop = Console.CursorTop - 1;
                    if (targetTop >= 0)
                    {
                        Console.SetCursorPosition(0, targetTop);
                    }
                }
                RenderRequest(what);
                WriteLine("<Enter>");
                WriteLine();
                return Task.FromResult(string.Empty);
            }
            else
            {
                WriteLine();
                return Task.FromResult(answer.Trim());
            }
        }

        public Task<bool> PromptYesNo(string message, bool defaultChoice)
        {
            Validate(message);
            CreateSpace();
            Write($" {message} ", ConsoleColor.Green);
            if (defaultChoice)
            {
                Write($"(y*/n) ", ConsoleColor.Yellow);
            }
            else
            {
                Write($"(y/n*) ", ConsoleColor.Yellow);
            }
            while (true)
            {
                var response = Console.ReadKey(true);
                switch (response.Key)
                {
                    case ConsoleKey.Enter:
                        WriteLine($"- <Enter>");
                        WriteLine();
                        return Task.FromResult(defaultChoice);
                }
                switch (response.KeyChar.ToString().ToLowerInvariant())
                {
                    case "y":
                        WriteLine("- yes");
                        WriteLine();
                        return Task.FromResult(true);
                    case "n":
                        WriteLine("- no");
                        WriteLine();
                        return Task.FromResult(false);
                }
            }
        }

        // Replaces the characters of the typed in password with asterisks
        // More info: http://rajeshbailwal.blogspot.com/2012/03/password-in-c-console-application.html
        public Task<string?> ReadPassword(string what)
        {
            Validate(what);
            RenderRequest(what);
            var password = new StringBuilder();
            try
            {
                var info = Console.ReadKey(true);
                while (info.Key != ConsoleKey.Enter)
                {
                    if (info.Key != ConsoleKey.Backspace)
                    {
                        Write("*");
                        password.Append(info.KeyChar);
                    }
                    else if (info.Key == ConsoleKey.Backspace)
                    {
                        if (password.Length > 0)
                        {
                            // remove one character from the list of password characters
                            password.Remove(password.Length - 1, 1);
                            // get the location of the cursor
                            var pos = Console.CursorLeft;
                            // move the cursor to the left by one character
                            Console.SetCursorPosition(pos - 1, Console.CursorTop);
                            // replace it with space
                            Write(" ");
                            // move the cursor to the left by one character again
                            Console.SetCursorPosition(pos - 1, Console.CursorTop);
                        }
                    }
                    info = Console.ReadKey(true);
                }
                // add a new line because user pressed enter at the end of their password
                WriteLine();
                _dirty = true;
                log.Dirty = true;
            }
            catch (Exception ex)
            {
                log.Error("Error reading Password: {@ex}", ex);
            }

            // Return null instead of emtpy string to save storage
            var ret = password.ToString();
            if (string.IsNullOrEmpty(ret))
            {
                return Task.FromResult<string?>(default);
            }
            else
            {
                return Task.FromResult<string?>(ret);
            }
        }

        /// <summary>
        /// Version of the picker where null may be returned
        /// </summary>
        /// <typeparam name="TSource"></typeparam>
        /// <typeparam name="TResult"></typeparam>
        /// <param name="what"></param>
        /// <param name="options"></param>
        /// <param name="creator"></param>
        /// <param name="nullLabel"></param>
        /// <returns></returns>
        public async Task<TResult?> ChooseOptional<TSource, TResult>(
            string what, IEnumerable<TSource> options,
            Func<TSource, Choice<TResult?>> creator,
            string nullLabel)
        {
            var baseChoices = options.Select(creator).ToList();
            if (!baseChoices.Any(x => !x.Disabled))
            {
                log.Warning("No options available");
                return default;
            }
            var defaults = baseChoices.Where(x => x.Default);
            var cancel = Choice.Create(default(TResult), nullLabel, _cancelCommand);
            if (!defaults.Any())
            {
                cancel.Command = "<Enter>";
                cancel.Default = true;
            }
            baseChoices.Add(cancel);
            return await ChooseFromMenu(what, baseChoices);
        }

        /// <summary>
        /// Print a (paged) list of targets for the user to choose from
        /// </summary>
        /// <param name="targets"></param>
        public async Task<T> ChooseRequired<S, T>(
            string what, 
            IEnumerable<S> options, 
            Func<S, Choice<T>> creator) 
        {
            var baseChoices = options.Select(creator).ToList();
            if (!baseChoices.Any(x => !x.Disabled))
            {
                throw new Exception("No options available for required choice");
            }
            return await ChooseFromMenu(what, baseChoices);
        }

        /// <summary>
        /// Print a (paged) list of choices for the user to choose from
        /// </summary>
        /// <param name="choices"></param>
        public async Task<T> ChooseFromMenu<T>(string what, List<Choice<T>> choices, Func<string, Choice<T>>? unexpected = null)
        {
            if (choices.Count == 0)
            {
                throw new Exception("No options available");
            }
            var defaults = choices.Where(x => x.Default);
            if (defaults.Count() > 1)
            {
                throw new Exception("Multiple defaults provided");
            }
            else if (defaults.Count() == 1 && defaults.First().Disabled)
            {
                throw new Exception("Default option is disabled");
            }
            var duplicates = choices.
                Where(c => c.Command != null).
                GroupBy(c => c.Command).
                Where(g => g.Count() > 1);
            if (duplicates.Any())
            {
                throw new Exception($"Duplicate command: {duplicates.First().Key}");
            }

            await WritePagedList(choices);

            Choice<T>? selected = null;
            do
            {
                var choice = await RequestString(what);
                if (string.IsNullOrWhiteSpace(choice))
                {
                    selected = choices.
                        Where(c => c.Default).
                        FirstOrDefault();
                }
                else
                {
                    selected = choices.
                        Where(t => string.Equals(t.Command?.Trim(), choice, StringComparison.InvariantCultureIgnoreCase)).
                        FirstOrDefault();

                    selected ??= choices.
                            Where(t => string.Equals(t.Description, choice, StringComparison.InvariantCultureIgnoreCase)).
                            FirstOrDefault();

                    if (selected != null && selected.Disabled)
                    {
                        var disabledReason = selected.DisabledReason ?? "Run as Administator to enable all features.";
                        log.Warning($"The option you have chosen is currently disabled. {disabledReason}");
                        selected = null;
                    }

                    if (selected == null && unexpected != null)
                    {
                        selected = unexpected(choice);
                    }
                }
            } while (selected == null);
            return selected.Item;
        }

        /// <summary>
        /// Print a (paged) list of targets for the user to choose from
        /// </summary>
        /// <param name="listItems"></param>
        public async Task WritePagedList(IEnumerable<Choice> listItems)
        {
            var currentIndex = 0;
            var currentPage = 0;
            CreateSpace();
            if (!listItems.Any())
            {
                WriteLine($" [empty] ");
                WriteLine();
                return;
            }

            while (currentIndex <= listItems.Count() - 1)
            {
                // Paging
                if (currentIndex > 0)
                {
                    if (await Continue())
                    {
                        currentPage += 1;
                    }
                    else
                    {
                        return;
                    }
                }
                var page = listItems.
                    Skip(currentPage * settings.UI.PageSize).
                    Take(settings.UI.PageSize);
                foreach (var target in page)
                {
                    if (target.Command == null)
                    {
                        var prefix = "";
                        if (listItems.Count() >= 100 && currentIndex < 99)
                        {
                            prefix = "  ";
                        } 
                        else if (listItems.Count() >= 10 && currentIndex < 9)
                        {
                            prefix = " ";
                        }
                        target.Command = $"{prefix}{currentIndex + 1}";
                    }

                    if (!string.IsNullOrEmpty(target.Command))
                    {
                        Write($" {target.Command}: ", target.Default ?
                            ConsoleColor.Green :
                            target.Disabled ?
                                ConsoleColor.DarkGray :
                                ConsoleColor.White);
                    }
                    else
                    {
                        Write($" * ");
                    }

                    WriteLine(target.Description, 
                        target.Disabled ? ConsoleColor.DarkGray : 
                        target.Color.HasValue ? target.Color.Value : null);
                    currentIndex++;
                }
            }
            WriteLine();
        }

        public string FormatDate(DateTime date) => date.ToString(settings.UI.DateFormat);
    }

}
