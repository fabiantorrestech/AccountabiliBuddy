package com.accountabilibuddy.shared.tasks

/**
 * The "@" word being typed in the Add sheet's field ([TaskTitleHelp.labelToken]): [start] is the index of its "@", [query] the text
 * after it up to the caret (spaces included, as a label's name may hold them).
 */
data class TaskLabelToken(val start: Int, val query: String) {
    /** Whether a label named [name] is offered for this token: its name starts with the query or holds it, without case. */
    fun matches(name: String): Boolean = name.contains(query, ignoreCase = true)
}
