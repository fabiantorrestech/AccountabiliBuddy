package com.accountabilibuddy.shared.tasks

/**
 * The "@" word being typed in the Add sheet's field ([TaskTitleHelp.labelToken]): [start] is the index of its "@", [query] the text
 * after it up to the caret (spaces included, as a label's name may hold them).
 */
data class TaskLabelToken(val start: Int, val query: String) {
    /** The query without the spaces typed after it ("@Deep " asks for "Deep"): what the suggestions are matched and ordered by. */
    val name: String get() = TaskTitleHelp.trimEndSpaces(query)

    /** Whether a label named [labelName] is offered for this token: its name holds [name], without case. */
    fun matches(labelName: String): Boolean = TaskNameFold.contains(labelName, name)

    /** Whether [labelName] starts with [name], without case. */
    fun startsWith(labelName: String): Boolean = TaskNameFold.startsWith(labelName, name)

    /** Whether [labelName] is exactly [name], without case (an exact match comes first). */
    fun isExact(labelName: String): Boolean = TaskNameFold.equals(labelName, name)
}
