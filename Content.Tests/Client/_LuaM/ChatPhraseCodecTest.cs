using Content.Client._LuaM.Phrases;
using NUnit.Framework;
using Robust.Client.Input;

namespace Content.Tests.Client._LuaM;

[TestFixture]
public sealed class ChatPhraseCodecTest
{
    [Test]
    public void KeyRoundTrip()
    {
        var phrase = new ChatPhrase
        {
            Name = "a|b^c",
            Text = "back\\slash",
            Icon = "chat",
            Target = ChatPhraseTarget.Radio,
            Key = new PhraseKey(Keyboard.Key.W, Control: true, Alt: true),
        };

        var loaded = ChatPhraseCodec.Deserialize(ChatPhraseCodec.Serialize(new[] { phrase, new ChatPhrase { Text = "x" } }));

        Assert.That(loaded, Has.Count.EqualTo(2));
        Assert.That(loaded[0].Name, Is.EqualTo(phrase.Name));
        Assert.That(loaded[0].Text, Is.EqualTo(phrase.Text));
        Assert.That(loaded[0].Target, Is.EqualTo(phrase.Target));
        Assert.That(loaded[0].Key, Is.EqualTo(phrase.Key));
        Assert.That(loaded[1].Key.IsNone);
    }

    [TestCase("")]
    [TestCase("Control")]
    [TestCase("MouseLeft")]
    [TestCase("200")]
    [TestCase("Nonsense")]
    public void BadKeyIsNone(string value)
    {
        Assert.That(PhraseKey.Parse(value).IsNone);
    }
}
