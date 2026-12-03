using UnityEngine;

public abstract class BaseDialogueData : ScriptableObject
{
    [Header("General Settings")]
    public float typingSpeed = 0.05f;
    public float autoProgressDelay = 1.5f;

    [Header("Content")]
    [TextArea(2, 10)]
    public string[] dialogueLines;
    public bool[] autoProgressLines;
    public bool[] endDialogueLines;

    [Header("Quest Condition Settings")]
    public Quest quest;
    public int questInProgressIndex = -1;
    public int questCompletedIndex = -1;
    public int noMoreQuestsIndex = -1;

    public virtual DialogueChoice[] GetChoices() => new DialogueChoice[0];
    public virtual bool AutoGiveQuestOnEnd => false;
    public virtual bool HandleQuestAtEnd => false;
}

[System.Serializable]
public class DialogueChoice
{
    public int dialogueIndex;
    [TextArea(2, 10)]
    public string[] choices;
    public int[] nextDialogueIndexes;
    public bool[] endDialogues;
    public SpecialActionType[] specialActions;
    public string[] specialTargetNames;

    public bool[] giveQuest;

    [System.NonSerialized] public Object[] specialTargets;
}