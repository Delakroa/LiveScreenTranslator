using LiveScreenTranslator.Reader;

internal static class DialogueEnglishChecks
{
    internal static void Verify()
    {
        int checks = 0;
        void Check(string original, string expected)
        {
            string result = DialogueEnglish.Normalize(original);
            if (result != expected || DialogueEnglish.Normalize(result) != result ||
                !TranslationGuard.PreservesTokens(original, result))
                throw new InvalidOperationException($"Dialogue English: {original}");
            checks++;
        }

        Check("The courier stopped dead.", "The courier stopped abruptly.");
        Check("The wolf stopped dead in its tracks.", "The wolf froze in place.");
        Check("Our raiding party stopped dead in their tracks.", "Our group of raiders froze in place.");
        Check("Her scouting party returned with 12 arrows.", "Her scouting group returned with 12 arrows.");
        Check("The fall knocked the wind out of me.", "The fall knocked the breath out of me.");
        Check("The soldier fell, the wind knocked clean out of him.", "The soldier fell, unable to breathe.");
        Check("I sat down, with the wind knocked out of me.", "I sat down, unable to breathe.");
        Check("They got back to their feet.", "They stood up again.");
        Check("I saw him get quickly back to his feet and square off with a bear.",
            "I saw him quickly stand up again and confront a bear.");
        Check("She squared off with the giant.", "She confronted the giant.");
        Check("“Look lively, scouts!”", "“Hurry up, scouts!”");
        Check("Look lively!", "Hurry up!");
        Check("What are you doin’ out here?", "What are you doing out here?");
        Check("Why are you standin' in my way?", "Why are you standing in my way?");
        Check("She’s waitin’ by the pier.", "She's waiting by the pier.");
        Check("Where are you headin’?", "Where are you heading?");

        foreach (string original in new[]
        {
            "The ship stopped dead ahead.", "We stopped dead leaves from falling.",
            "He tried to look lively, but he was tired.", "Our party is tonight.",
            "The scouting partygoers arrived.", "The strike team reached the cave.",
            "The wind blew out of the west.", "A party of 5.", "The raiding parties are gone.",
            "We must get back to our team.", "They carried the wooden square off with them.",
            "She called him ‘Martin’ yesterday.", "I saw the ‘cabin’ sign.",
            "Are you doin'it again?", "Don't remove the apostrophe.",
            "Press Enter to join a scouting party.", "Tap [A] to meet a raiding party.",
            "{name} stopped dead.", "The raiding party lost 10% of its supplies.",
            "Go!", "", "That is the path to the tower."
        })
            Check(original, original);

        Console.WriteLine($"PASS: {checks} dialogue English checks");
    }
}
