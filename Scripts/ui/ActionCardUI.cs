using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{

    private Label CardLine(string text, string token)
    {
        var label = Title(text, 12, Ui.Colour(token));
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        return label;
    }
}
