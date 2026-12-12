(
    local folder = getFilenamePath (getSourceFileName())
    local connector = folder + "StudioScene.py"
    if not doesFileExist connector do connector = folder + "..\\ArchiTecStudio\\StudioScene.py"
    python.ExecuteFile connector
)
