from importlib.metadata import requires


def test_no_required_dependencies():
    assert not requires("eyepop")
