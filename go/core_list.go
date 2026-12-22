package eyepop

import "slices"

// A state shares its lists with the states before it, so a list is replaced and never written. Each function returns a new list.

func appended[T any](list []T, item T) []T {
	return slices.Concat(list, []T{item})
}

func inserted[T any](list []T, index int, item T) []T {
	return slices.Concat(list[:index], []T{item}, list[index:])
}

func removed[T any](list []T, drop func(T) bool) []T {
	return slices.DeleteFunc(slices.Clone(list), drop)
}

func changed[T any](list []T, change func(*T)) []T {
	fresh := slices.Clone(list)
	for i := range fresh {
		change(&fresh[i])
	}
	return fresh
}
